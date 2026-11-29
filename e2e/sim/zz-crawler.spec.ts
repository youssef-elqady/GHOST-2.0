import { expect, test, type Page } from '@playwright/test'
import * as fs from 'node:fs'

/**
 * Click crawler: runs after the simulation on the data it left (90 days). For every admin page and every staff screen it
 * finds every visible button, link, tab and select, uses each one in a real browser, takes a screenshot after the use, and
 * records errors (page error, console error, failed API call, horizontal overflow). Output: sim-results/crawl.json and crawl.md.
 * Only log-out, deactivate/delete and password-reset controls are skipped, so the test accounts stay usable. Confirm dialogs are dismissed.
 */
const API = 'http://localhost:5153'
const pw = process.env.E2E_PASSWORD ?? ''
const SKIP = /تسجيل الخروج|تعطيل|حذف|إعادة تعيين|كلمة المرور/
const CONTROLS = 'button:visible, a[href]:visible, [role="tab"]:visible, select:visible, summary:visible, input[type="checkbox"]:visible'
const MAX_PER_SCREEN = 70

type Row = { screen: string; kind: string; label: string; result: 'ok' | 'error' | 'skipped'; detail: string; shot: string }
const rows: Row[] = []

async function attach(page: Page, bag: string[]) {
  page.on('pageerror', (e) => bag.push('pageerror: ' + e.message.slice(0, 150)))
  page.on('console', (m) => { if (m.type() === 'error' && !/status of (401|404)|Failed to load resource.*(401|404)/.test(m.text())) bag.push('console: ' + m.text().slice(0, 150)) })
  page.on('response', (r) => { if (r.url().startsWith(API) && r.status() >= 400 && r.status() !== 401 && !(r.status() === 404 && /\/current$/.test(new URL(r.url()).pathname))) bag.push(`api ${r.status()} ${r.request().method()} ${new URL(r.url()).pathname}`) })
  page.on('dialog', (d) => void d.dismiss())
}

async function crawl(page: Page, screen: string, reset: () => Promise<void>, bag: string[]) {
  await reset()
  const count = Math.min(await page.locator(CONTROLS).count(), MAX_PER_SCREEN)
  await page.screenshot({ path: `sim-results/crawl/${screen}-00-start.jpg`, type: 'jpeg', quality: 55, fullPage: true })
  for (let i = 0; i < count; i++) {
    if (i > 0) await reset()
    const el = page.locator(CONTROLS).nth(i)
    if (!(await el.isVisible().catch(() => false))) { rows.push({ screen, kind: '?', label: `#${i}`, result: 'skipped', detail: 'not visible after reset', shot: '' }); continue }
    const kind = await el.evaluate((n) => n.tagName.toLowerCase() + (n.getAttribute('role') ? ':' + n.getAttribute('role') : ''))
    const label = ((await el.innerText().catch(() => '')).trim() || (await el.getAttribute('aria-label')) || (await el.getAttribute('title')) || `#${i}`).replace(/\s+/g, ' ').slice(0, 60)
    if (SKIP.test(label)) { rows.push({ screen, kind, label, result: 'skipped', detail: 'account-breaking control, not used on purpose', shot: '' }); continue }
    const before = bag.length
    let detail = 'used'
    const disabled = await el.isDisabled().catch(() => false)
    if (disabled) { rows.push({ screen, kind, label, result: 'skipped', detail: 'disabled by design (not clickable)', shot: '' }); continue }
    try {
      if (kind.startsWith('select')) {
        const n = await el.locator('option').count()
        for (let o = 0; o < Math.min(n, 6); o++) { await el.selectOption({ index: o }, { timeout: 3000 }); await page.waitForTimeout(250) }
        detail = `selected ${Math.min(n, 6)} options`
      } else {
        await el.click({ timeout: 3000, noWaitAfter: true })
        await page.waitForTimeout(450)
      }
    } catch (e) { detail = 'could not use: ' + String(e).split('\n')[0].slice(0, 100) }
    const overflow = await page.evaluate(() => document.documentElement.scrollWidth - window.innerWidth).catch(() => 0)
    const shot = `crawl/${screen}-${String(i + 1).padStart(2, '0')}.jpg`
    await page.screenshot({ path: `sim-results/${shot}`, type: 'jpeg', quality: 50 }).catch(() => undefined)
    const errs = bag.slice(before)
    if (overflow > 4) errs.push(`horizontal overflow ${overflow}px`)
    rows.push({ screen, kind, label, result: errs.length || detail.startsWith('could not') ? 'error' : 'ok', detail: errs.length ? errs.join(' | ') : detail, shot })
    await page.keyboard.press('Escape').catch(() => undefined)
  }
}

test('click every control on every screen, with 90 days of data', async ({ browser, playwright }) => {
  test.setTimeout(50 * 60_000)
  fs.mkdirSync('sim-results/crawl', { recursive: true })
  const bag: string[] = []

  // A running session and an open shift, so the staff session controls and the close-shift form exist.
  const req = await playwright.request.newContext()
  const login = async (u: string) => (await (await req.post(`${API}/api/auth/login`, { data: { username: u, password: pw }, headers: { 'X-GHOST-Request': '1' } })).json()).accessToken as string
  const A = await login('e2e_admin'); const S = await login('e2e_staff')
  const h = (t: string) => ({ Authorization: `Bearer ${t}`, 'X-GHOST-Request': '1' })
  const day = await (await req.post(`${API}/api/business-days/ensure-open`, { headers: h(S) })).json()
  const me = (await (await req.get(`${API}/api/users?pageSize=50`, { headers: h(A) })).json()).items.find((u: { userName: string }) => u.userName === 'e2e_staff')
  let shift = await req.get(`${API}/api/shifts/current`, { headers: h(S) })
  if (shift.status() === 404) { await req.post(`${API}/api/business-days/${day.businessDayId}/shifts`, { data: { staffUserId: me.id, openingCash: 1000 }, headers: h(S) }); shift = await req.get(`${API}/api/shifts/current`, { headers: h(S) }) }
  const sh = await shift.json()
  const devs = await (await req.get(`${API}/api/devices`, { headers: h(A) })).json()
  const started = await req.post(`${API}/api/sessions`, { data: { shiftId: sh.id, deviceId: devs[0].id, playType: 'Single' }, headers: h(S) })
  console.log('CRAWL setup: shift', sh.id, 'session start', started.status())

  // admin
  const actx = await browser.newContext({ viewport: { width: 1366, height: 800 } }); const ap = await actx.newPage(); await attach(ap, bag)
  await ap.goto('/admin/login'); await ap.getByPlaceholder('اسم المستخدم').fill('e2e_admin'); await ap.getByPlaceholder('كلمة المرور').fill(pw)
  await ap.getByRole('button', { name: 'تسجيل الدخول' }).click(); await ap.waitForURL(/\/admin$/)
  for (const r of ['', '/shifts', '/devices', '/users-roles', '/products', '/inventory', '/sales', '/sessions', '/cash-reconciliation', '/reports', '/settings', '/audit-logs', '/employees', '/analytics', '/attendance', '/profit', '/suppliers']) {
    const name = 'admin' + (r.replace(/\W/g, '-') || '-home')
    await crawl(ap, name, async () => { await ap.goto('/admin' + r); await ap.waitForLoadState('networkidle', { timeout: 5000 }).catch(() => undefined); await ap.waitForTimeout(300) }, bag)
    console.log(`CRAWL ${name}: ${rows.filter((x) => x.screen === name).length} controls`)
  }

  // staff: each nav screen, reset = reload and open that screen
  const sctx = await browser.newContext({ viewport: { width: 1366, height: 800 } }); const sp = await sctx.newPage(); await attach(sp, bag)
  await sp.goto('/'); await sp.getByPlaceholder('اسم المستخدم').fill('e2e_staff'); await sp.getByPlaceholder('كلمة المرور').fill(pw)
  await sp.getByRole('button', { name: 'تسجيل الدخول' }).click(); await sp.getByText('E2E Staff').first().waitFor()
  for (const nav of ['الرئيسية', 'الأجهزة والجلسات', 'الطلبات والمنتجات', 'توريد المخزون', 'الفواتير والمدفوعات', 'شيفتي', 'سجل نشاطي']) {
    const name = 'staff-' + nav.replace(/\s/g, '-')
    await crawl(sp, name, async () => { await sp.goto('/'); await sp.getByText('E2E Staff').first().waitFor(); await sp.getByRole('button', { name: new RegExp(nav) }).first().click(); await sp.waitForTimeout(700) }, bag)
    console.log(`CRAWL ${name}: ${rows.filter((x) => x.screen === name).length} controls`)
  }

  const summary = { total: rows.length, ok: rows.filter((r) => r.result === 'ok').length, error: rows.filter((r) => r.result === 'error').length, skipped: rows.filter((r) => r.result === 'skipped').length, screens: [...new Set(rows.map((r) => r.screen))].length }
  fs.writeFileSync('sim-results/crawl.json', JSON.stringify({ summary, rows }, null, 1))
  const md = ['# Click crawler, every visible control on every screen', '', JSON.stringify(summary), '', '| screen | control | kind | result | detail | screenshot |', '|---|---|---|---|---|---|', ...rows.map((r) => `| ${r.screen} | ${r.label.replace(/\|/g, '/')} | ${r.kind} | ${r.result} | ${r.detail.replace(/\|/g, '/').slice(0, 140)} | ${r.shot} |`)]
  fs.writeFileSync('sim-results/crawl.md', md.join('\n'))
  console.log('CRAWL SUMMARY ' + JSON.stringify(summary))
  console.log('CRAWL ERRORS\n' + rows.filter((r) => r.result === 'error').map((r) => `${r.screen} | ${r.label} | ${r.detail}`).join('\n'))
  expect(summary.total).toBeGreaterThan(100)
})
