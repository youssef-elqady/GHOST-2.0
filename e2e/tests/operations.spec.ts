import { expect, test } from '@playwright/test'
import { pageReady } from './support/helpers'

// Role separation, plain copy and the shift flow, with screenshots. Real API, throwaway DB (CI only).
const pw = process.env.E2E_PASSWORD ?? ''
const API = 'http://localhost:5153'
const bad = /\bAPI\b|endpoint|HTTP \d{3}|الذاكرة|توضيحي|Demo|يلزم|تعذر الاتصال/
const navs = ['الرئيسية', 'الأجهزة والجلسات', 'الطلبات والمنتجات', 'توريد المخزون', 'الفواتير والمدفوعات', 'شيفتي', 'سجل نشاطي']

test('staff flow: login, open shift, every staff screen; admin sees the shift', async ({ page, browser, request }) => {
  test.setTimeout(180_000)
  const problems: string[] = []
  const watch = (p: typeof page) => {
    p.on('pageerror', (e) => problems.push('pageerror ' + e.message))
    p.on('console', (m) => { if (m.type() === 'error' && !/status of (401|404)/.test(m.text())) problems.push('console ' + m.text().slice(0, 200)) })
    p.on('requestfailed', (r) => { if (r.url().includes('/api/') && !(r.failure()?.errorText ?? '').includes('ABORTED')) problems.push(`network ${r.method()} ${new URL(r.url()).pathname}`) })
    p.on('response', (r) => { if (r.url().includes('/api/') && r.status() >= 500) problems.push(`${r.status()} ${new URL(r.url()).pathname}`) })
  }
  watch(page)

  const lg = await request.post(`${API}/api/auth/login`, { data: { username: 'e2e_admin', password: pw }, headers: { 'X-GHOST-Request': '1' } })
  const token = (await lg.json()).accessToken
  const auth = { Authorization: `Bearer ${token}` }
  const today = new Date().toISOString().slice(0, 10)
  console.log('open business day', (await request.post(`${API}/api/business-days`, { data: { businessDate: today }, headers: auth })).status())
  console.log('seed devices', (await request.post(`${API}/api/devices/seed-defaults`, { headers: auth })).status())

  await page.goto('/')
  await page.screenshot({ path: 'test-results/shot-01-login.png', fullPage: true })
  await page.getByPlaceholder('اسم المستخدم').fill('e2e_staff')
  await page.getByPlaceholder('كلمة المرور').fill(pw)
  await page.getByRole('button', { name: 'تسجيل الدخول' }).click()
  await expect(page.getByText('E2E Staff').first()).toBeVisible()

  const open = page.getByText('شيفتي').first()
  await open.click()
  await page.waitForLoadState('networkidle')
  await page.screenshot({ path: 'test-results/shot-02-staff-shift-form.png', fullPage: true })
  // an earlier spec may already have opened this staff member's shift: open it only when the open-shift form is shown
  const openBtn = page.getByRole('button', { name: 'فتح الشيفت' })
  if (await openBtn.count()) {
    // Opening takes no typing (owner, 19:13; blind close, 5 Dec 2026): there is no cash input to fill.
    await expect(page.locator('input[inputmode="decimal"]')).toHaveCount(0)
    await openBtn.click()
  }
  await expect(page.getByText('شيفت مفتوح').first()).toBeVisible()

  let i = 3
  for (const n of navs) {
    await page.getByRole('button', { name: new RegExp(n) }).first().click().catch(() => problems.push('nav missing ' + n))
    await page.waitForLoadState('networkidle')
    await page.screenshot({ path: `test-results/shot-${String(i++).padStart(2, '0')}-staff-${n.replace(/\s/g, '_')}.png`, fullPage: true })
    const t = await page.locator('body').innerText()
    if (bad.test(t)) problems.push(`bad copy on staff screen ${n}: ${t.match(bad)?.[0]}`)
    expect(t).not.toContain('E2E Admin')
  }

  const ctx = await browser.newContext()
  const ap = await ctx.newPage()
  watch(ap)
  await ap.goto('/admin/login')
  await ap.screenshot({ path: 'test-results/shot-20-admin-login.png', fullPage: true })
  await ap.getByPlaceholder('اسم المستخدم').fill('e2e_admin')
  await ap.getByPlaceholder('كلمة المرور').fill(pw)
  await ap.getByRole('button', { name: 'تسجيل الدخول' }).click()
  await ap.waitForURL(/\/admin$/)
  for (const r of ['', '/shifts', '/devices', '/users-roles', '/products', '/inventory', '/sales', '/sessions', '/cash-reconciliation', '/reports', '/settings', '/audit-logs', '/employees', '/analytics']) {
    await ap.goto('/admin' + r)
    await pageReady(ap)
    await ap.screenshot({ path: `test-results/shot-3${r.replace(/[^a-z]/g, '') || 'home'}.png`.replace('shot-3', 'shot-3-admin-'), fullPage: true })
    const t = await ap.locator('body').innerText()
    if (bad.test(t)) problems.push(`bad copy on admin${r}: ${t.match(bad)?.[0]}`)
    // The admin shell checks the session before it renders a page, so a body read taken right after networkidle can land
    // on the "checking" placeholder (6 Dec 2026: the shifts page was still loading and the row was not there yet, which
    // failed this spec while nothing was wrong). Wait for the row instead of reading the page once.
    if (r === '/shifts') await expect(ap.getByText('E2E Staff').first(), 'the staff member has a shift row on the admin shifts page').toBeVisible({ timeout: 20_000 })
  }
  expect(problems).toEqual([])
})
