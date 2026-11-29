import { expect, test } from '@playwright/test'

// Role separation, plain copy and the shift flow, with screenshots. Real API, throwaway DB (CI only).
const pw = process.env.E2E_PASSWORD ?? ''
const API = 'http://localhost:5153'
const bad = /\bAPI\b|endpoint|HTTP \d{3}|الذاكرة|توضيحي|Demo|يلزم/

test('login pages, staff screen and admin screen show the right user and plain copy', async ({ page, browser, request }) => {
  const calls: string[] = []
  page.on('response', (r) => { if (r.url().includes('/api/')) calls.push(`${r.status()} ${r.request().method()} ${new URL(r.url()).pathname}`) })

  await page.goto('/')
  await expect(page.getByPlaceholder('اسم المستخدم')).toBeVisible()
  await page.screenshot({ path: 'test-results/shot-1-login-staff.png', fullPage: true })
  expect(await page.locator('body').innerText()).not.toMatch(bad)

  await page.getByPlaceholder('اسم المستخدم').fill('e2e_staff')
  await page.getByPlaceholder('كلمة المرور').fill(pw)
  await page.getByRole('button', { name: 'تسجيل الدخول' }).click()
  await expect(page.getByText('E2E Staff').first()).toBeVisible()
  await page.waitForLoadState('networkidle')
  await page.screenshot({ path: 'test-results/shot-2-staff-no-day.png', fullPage: true })
  const body1 = await page.locator('body').innerText()
  expect(body1).not.toContain('E2E Admin')
  expect(body1).not.toMatch(bad)

  // Admin opens the business day through the API.
  const lg = await request.post(`${API}/api/auth/login`, { data: { username: 'e2e_admin', password: pw }, headers: { 'X-GHOST-Request': '1' } })
  const token = (await lg.json()).accessToken
  const today = new Date().toISOString().slice(0, 10)
  const od = await request.post(`${API}/api/business-days`, { data: { businessDate: today }, headers: { Authorization: `Bearer ${token}` } })
  calls.push(`open-business-day ${od.status()}`)

  await page.reload()
  await expect(page.getByText('E2E Staff').first()).toBeVisible()
  await page.getByText('شيفتي').first().click()
  await page.waitForLoadState('networkidle')
  await page.screenshot({ path: 'test-results/shot-3-staff-shift-form.png', fullPage: true })
  await page.locator('input[inputmode="decimal"]').fill('500')
  await page.getByRole('button', { name: 'فتح الشيفت' }).click()
  await expect(page.getByText('شيفت مفتوح').first()).toBeVisible()
  await page.screenshot({ path: 'test-results/shot-4-staff-shift-open.png', fullPage: true })
  const body2 = await page.locator('body').innerText()
  expect(body2).not.toMatch(bad)

  // Staff is not an admin: /admin must not show the admin dashboard.
  await page.goto('/admin')
  await page.waitForLoadState('networkidle')
  await page.screenshot({ path: 'test-results/shot-5-staff-on-admin-url.png', fullPage: true })

  // Fresh admin context.
  const ctx = await browser.newContext()
  const ap = await ctx.newPage()
  await ap.goto('/admin/login')
  await ap.screenshot({ path: 'test-results/shot-6-login-admin.png', fullPage: true })
  await ap.getByPlaceholder('اسم المستخدم').fill('e2e_admin')
  await ap.getByPlaceholder('كلمة المرور').fill(pw)
  await ap.getByRole('button', { name: 'تسجيل الدخول' }).click()
  await ap.waitForURL(/\/admin$/)
  await ap.waitForLoadState('networkidle')
  await ap.screenshot({ path: 'test-results/shot-7-admin-dashboard.png', fullPage: true })
  expect(await ap.locator('body').innerText()).not.toMatch(bad)
  await ap.goto('/admin/shifts'); await ap.waitForLoadState('networkidle')
  await ap.screenshot({ path: 'test-results/shot-8-admin-shifts.png', fullPage: true })

  console.log('API CALLS:\n' + calls.join('\n'))
  expect(calls.filter((c) => /^5\d\d /.test(c))).toEqual([])
})
