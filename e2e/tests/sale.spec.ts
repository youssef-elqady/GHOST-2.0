import { openShiftWithDrawer, pageReady } from './support/helpers'
import { expect, test, type Page } from '@playwright/test'
import { latinWords } from './support/helpers'

// Seeded flow on real data: Admin adds a product in the UI, Staff receives stock, Admin approves it,
// Staff sells it for cash and starts a session in the UI, Admin sees the results. Real API, throwaway DB (CI only).
const pw = process.env.E2E_PASSWORD ?? ''
const API = 'http://localhost:5153'
const bad = /\bAPI\b|endpoint|HTTP \d{3}|الذاكرة|توضيحي|Demo|يلزم|تعذر الاتصال/
const name = 'كولا اختبار'

async function signIn(page: Page, start: string, user: string) {
  await page.goto(start)
  await page.getByPlaceholder('اسم المستخدم').fill(user)
  await page.getByPlaceholder('كلمة المرور').fill(pw)
  await page.getByRole('button', { name: 'تسجيل الدخول' }).click()
}

test('product, recorded receipt, cash sale, session, admin views', async ({ browser, request }) => {
  test.setTimeout(240_000)

  const problems: string[] = []
  const login = async (u: string) => (await (await request.post(`${API}/api/auth/login`, { data: { username: u, password: pw }, headers: { 'X-GHOST-Request': '1' } })).json()).accessToken as string
  const adminTok = await login('e2e_admin'); const staffTok = await login('e2e_staff')
  const A = { Authorization: `Bearer ${adminTok}` }; const S = { Authorization: `Bearer ${staffTok}` }
  await request.post(`${API}/api/business-days`, { data: { businessDate: new Date().toISOString().slice(0, 10) }, headers: A })
  let sh = await request.get(`${API}/api/shifts/current`, { headers: S })
  if (sh.status() === 404) {
    const day = await (await request.get(`${API}/api/business-days/current`, { headers: S })).json()
    const me = (await (await request.get(`${API}/api/users?pageSize=50`, { headers: A })).json()).items.find((u: { userName: string }) => u.userName === 'e2e_staff')
    await openShiftWithDrawer(request, S, A)
    sh = await request.get(`${API}/api/shifts/current`, { headers: S })
  }
  const shift = await sh.json()

  const devs = await (await request.get(`${API}/api/devices`, { headers: A })).json()
  for (const d of devs) console.log('rates', d.name, (await request.put(`${API}/api/devices/${d.id}/rates`, { headers: A, data: { rates: [{ playType: 'Single', hourlyRate: 30 }, { playType: 'Multi', hourlyRate: 45 }] } })).status())
  const ctxA = await browser.newContext(); const ap = await ctxA.newPage()
  const ctxS = await browser.newContext(); const sp = await ctxS.newPage()
  for (const p of [ap, sp]) {
    p.on('pageerror', (e) => problems.push('pageerror ' + e.message))
    p.on('console', (m) => { if (m.type() === 'error' && !/status of (401|404)/.test(m.text())) problems.push('console ' + m.text().slice(0, 200)) })
    p.on('response', (r) => { if (r.url().includes('/api/') && r.status() >= 400 && !(r.status() === 404 && /\/(shifts|business-days)\/current$/.test(new URL(r.url()).pathname)) && r.status() !== 401) problems.push(`${r.status()} ${r.request().method()} ${new URL(r.url()).pathname}`) })
    p.on('dialog', (d) => void d.accept())
  }
  const shot = (p: Page, n: string) => p.screenshot({ path: `test-results/flow-${n}.png`, fullPage: true })

  // 1. Admin adds a product in the UI
  await signIn(ap, '/admin/login', 'e2e_admin'); await ap.waitForURL(/\/admin$/)
  await ap.goto('/admin/products'); await pageReady(ap)
  await ap.getByRole('button', { name: 'إضافة منتج', exact: true }).click() // the add form is collapsed by design
  const form = ap.getByRole('form', { name: 'إضافة منتج' })
  await form.getByLabel('الاسم').fill(name)
  await form.getByLabel('سعر البيع (ج.م)').fill('20')
  await expect(form.getByTestId('name-counter')).toContainText('/ 150')
  await expect(form.getByLabel('وحدة البيع')).toHaveValue('قطعة')
  await shot(ap, '01-admin-add-product-form')
  await form.getByRole('button', { name: 'إضافة' }).click()
  await expect(ap.getByTestId('toast-region')).toContainText('تمت إضافة المنتج')
  await expect(ap.locator('article', { hasText: name }).first()).toBeVisible()
  await shot(ap, '02-admin-products-with-item')

  // 2. Staff records a stock receipt (cost 10 x 10 from the open drawer) through the API
  const prods = await (await request.get(`${API}/api/products`, { headers: S })).json()
  const prod = prods.find((p: { name: string }) => p.name === name)
  const rc = await request.post(`${API}/api/stock-receipts`, { headers: S, data: { shiftId: shift.id, supplierName: 'مورد اختبار', invoiceReference: 'T-1', idempotencyKey: 'e2e-' + Date.now(), items: [{ productId: prod.id, quantity: 10, unitCost: 10 }] } })
  console.log('receipt', rc.status())
  expect(rc.status()).toBeLessThan(300)

  // 3. The receipt is recorded the moment staff submit it - no approval step (owner's rule, 3 Dec 2026)
  await ap.goto('/admin/inventory'); await pageReady(ap)
  await shot(ap, '03-admin-inventory-recorded')
  await ap.getByRole('button', { name: 'تفاصيل' }).first().click()
  await expect(ap.getByRole('dialog', { name: 'تفاصيل الاستلام' })).toContainText('معتمد')
  await shot(ap, '04-admin-inventory-recorded')

  // 4. Staff sells it for cash in the UI
  await signIn(sp, '/', 'e2e_staff'); await expect(sp.getByText('E2E Staff').first()).toBeVisible()
  await sp.getByRole('button', { name: /الطلبات والمنتجات/ }).first().click()
  await sp.waitForTimeout(1500)
  await sp.getByLabel('بحث عن منتج أو باركود').fill(name) // the POS opens on category tiles; search spans every category
  // The card carries a second button for its details sheet, so pick the product card itself, never the info button.
  await sp.locator('.pos-card').filter({ hasText: name }).first().click()
  await sp.getByRole('button', { name: 'زيادة' }).click()
  await shot(sp, '05-staff-pos-cart')
  // change helper: display only
  const recv = sp.getByLabel(/المبلغ المستلم من العميل/)
  await expect(sp.getByTestId('pos-change-result'), 'empty input shows nothing').toHaveCount(0)
  await recv.fill('100000')
  await expect(sp.getByTestId('pos-change-result')).toContainText('الباقي للعميل')
  await shot(sp, '05b-staff-pos-change')
  await recv.fill('0')
  await expect(sp.getByTestId('pos-change-result')).toContainText('المتبقي على العميل')
  await shot(sp, '05c-staff-pos-short')
  await recv.fill('100000')
  await sp.getByRole('button', { name: 'تأكيد البيع نقدًا' }).click()
  await expect(sp.getByText(/تم البيع/).first()).toBeVisible()
  await expect(sp.getByTestId('receipt-change')).toContainText('الباقي للعميل')
  await shot(sp, '06-staff-pos-sold')

  // 5. Staff starts a session on an available device in the UI
  await sp.getByRole('button', { name: /الأجهزة والجلسات/ }).first().click()
  await sp.waitForTimeout(1500)
  await sp.locator('button.device-card.available').first().click({ timeout: 20_000 })
  await shot(sp, '07-staff-session-modal')
  await sp.getByRole('button', { name: 'بدء الجلسة' }).click()
  await sp.waitForTimeout(1500)
  await shot(sp, '08-staff-session-started')
  // 5b. Staff ends the running session; it must leave the running state and bill gaming time
  await sp.getByRole('button', { name: /الرئيسية/ }).first().click()
  await sp.waitForTimeout(1000)
  await expect(sp.locator('button.device-card.playing').first()).toContainText('فتح الجلسة الجارية')
  await sp.locator('button.device-card', { hasText: 'قيد التشغيل' }).first().click({ timeout: 20_000 })
  await shot(sp, '08b-staff-session-manage')
  // 5b-2. Staff adds a product to the running session in the modal; it must show on the list with no error, then land once on the bill
  const itemsPanel = sp.getByLabel('منتجات الجلسة')
  await itemsPanel.getByRole('button', { name: /كولا اختبار/ }).first().click()
  await expect(itemsPanel.getByRole('alert')).toHaveCount(0)
  await expect(itemsPanel.getByText(/كولا اختبار/).nth(1)).toBeVisible({ timeout: 10_000 })
  await shot(sp, '08b2-staff-session-item-added')
  // the same product again is one row with its quantity, not a second row; the modal list scrolls inside
  await itemsPanel.getByRole('button', { name: /كولا اختبار/ }).first().click()
  const itemRows = itemsPanel.getByTestId('session-item-row')
  await expect(itemRows).toHaveCount(1)
  await expect(itemRows.first()).toContainText('× 2', { timeout: 10_000 })
  await shot(sp, '08b3-staff-session-item-grouped')
  await itemRows.first().getByRole('button', { name: 'إنقاص' }).click()
  await expect(itemRows.first()).toContainText('× 1', { timeout: 10_000 })
  await expect(sp.getByRole('button', { name: 'إنهاء الجلسة' })).toBeInViewport()
  await expect(sp.getByRole('button', { name: 'نقل الجلسة' }), 'the transfer button is fully visible without scrolling').toBeInViewport({ ratio: 1 })
  await sp.getByRole('button', { name: 'إنهاء الجلسة' }).click()
  await sp.getByRole('button', { name: 'نعم، أنهِ الجلسة' }).click()
  await expect(sp.getByText('انتهت الجلسة')).toBeVisible()
  await expect(sp.getByText('قيمة الوقت (تقديرية)')).toBeVisible()
  await shot(sp, '08c-staff-session-ended')
  await sp.getByRole('button', { name: 'لاحقًا' }).click()
  await expect(sp.locator('button.device-card', { hasText: 'قيد التشغيل' })).toHaveCount(0, { timeout: 15_000 })
  // 5c. Staff bills the ended session in the POS (cash), so gaming revenue exists
  await sp.getByRole('button', { name: /الطلبات والمنتجات/ }).first().click()
  await sp.waitForTimeout(1500)
  const sessionOptions = sp.getByLabel(/ربط بجلسة منتهية/).locator('option')
  const optionsBefore = await sessionOptions.count()
  expect(await sessionOptions.nth(1).textContent(), 'the session option names its device').toContain('·')
  await sp.getByLabel(/ربط بجلسة منتهية/).selectOption({ index: 1 })
  await expect(sp.getByText(/أضيف أثناء الجلسة ·/), 'the POS items panel names the device').toBeVisible()
  await shot(sp, '08d-staff-bill-session')
  await sp.getByRole('button', { name: 'تأكيد البيع نقدًا' }).click()
  await expect(sp.getByText(/تم البيع/).first()).toBeVisible()
  await shot(sp, '08e-staff-session-billed')
  await expect(sessionOptions, 'the billed session leaves the list').toHaveCount(optionsBefore - 1)
  // 5d. The printed invoice: header, number, date, cashier, lines, total, payment method, thank-you. Print layout is rendered to a PDF and an image.
  await sp.getByRole('button', { name: 'طباعة الفاتورة' }).click()
  const sheet = sp.getByTestId('invoice-sheet')
  await expect(sheet).toContainText('GHOST')
  await expect(sheet).toContainText('فاتورة')
  await expect(sheet).toContainText('GS-')
  await expect(sheet).toContainText('التاريخ')
  await expect(sheet).toContainText('الكاشير')
  const play = sheet.getByTestId('invoice-play')
  for (const label of ['الجهاز', 'بداية الوقت', 'نهاية الوقت', 'المدة (دقيقة:ثانية)', 'نوع اللعب', 'سعر الساعة', 'إجمالي اللعب']) await expect(play).toContainText(label)
  const invoiceProducts = sheet.getByTestId('invoice-products')
  for (const label of ['الصنف', 'العدد', 'السعر', 'إجمالي المنتجات']) await expect(invoiceProducts).toContainText(label)
  await expect(sheet).toContainText('المطلوب')
  await expect(sheet).toContainText('نقدًا')
  await expect(sheet).toContainText('شكرًا لاختياركم GHOST')
  await sp.evaluate(() => document.body.classList.add('receipt-printing'))
  await sp.emulateMedia({ media: 'print' })
  await expect(sheet).toBeVisible()
  await sp.screenshot({ path: 'test-results/08f-invoice-print.png', fullPage: true })
  await sp.pdf({ path: 'test-results/08f-invoice.pdf', preferCSSPageSize: true })
  await sp.emulateMedia({ media: 'screen' })
  await sp.evaluate(() => document.body.classList.remove('receipt-printing'))
  await sp.getByRole('button', { name: /سجل نشاطي/ }).first().click()
  await sp.waitForTimeout(1500)
  const history = sp.locator('main')
  await expect(history).toContainText('فاتورة')
  await expect(history, 'staff history shows no amounts').not.toContainText('ج.م')
  await shot(sp, '09-staff-history')
  await sp.getByRole('button', { name: /الفواتير والمدفوعات/ }).first().click()
  await sp.waitForTimeout(1500)
  await shot(sp, '10-staff-invoices')
  await expect(sp.getByText('فواتيرك')).toBeVisible()
  await expect(sp.locator('.inner-page')).not.toContainText('ج.م')

  // 6. Admin sees the results
  for (const [r, n] of [['/sales', '11-admin-sales'], ['/sessions', '12-admin-sessions'], ['/products', '13-admin-products-stock'], ['/cash-reconciliation', '14-admin-reconciliation'], ['/shifts', '15-admin-shifts'], ['', '16-admin-overview'], ['/reports', '17-admin-reports'], ['/audit-logs', '18-admin-audit']]) {
    await ap.goto('/admin' + r); await pageReady(ap)
    await shot(ap, n)
    const t = await ap.locator('body').innerText()
    if (bad.test(t)) problems.push(`bad copy ${r}: ${t.match(bad)?.[0]}`)
    const latin = latinWords(t)
    if (latin.length) console.log(`LATIN LEAK on populated page /admin${r}: ${latin.join(', ')}`)
    if (r === '/products') {
      const list = await (await request.get(`${API}/api/products`, { headers: A })).json()
      expect(list.find((p: { name: string }) => p.name === name)?.stockQuantity, 'stock after the sale (10 received, 2 sold, 1 added to the session)').toBe(7)
    }
  }
  // dashboard cards lead to the page that owns them
  await ap.goto('/admin'); await expect(ap.getByTestId('stat-today')).toContainText('ج.م', { timeout: 20_000 })
  await expect(ap.getByTestId('stat-today')).toContainText('وقت اللعب')
  await shot(ap, '16a-admin-dashboard-links')
  await ap.getByTestId('stat-today').click(); await ap.waitForURL(/\/admin\/sales$/)
  await ap.goto('/admin'); await expect(ap.getByTestId('go-pricing')).toBeVisible({ timeout: 20_000 })
  // the receipts panel link is gone: a receipt is recorded, not queued for approval (3 Dec 2026)
  await ap.goto('/admin/inventory'); await ap.waitForURL(/\/admin\/inventory$/)
  // The app renews the session on its own. A "تسجيل الدخول مجددًا" banner here is the defect, not a runner hiccup, so this
  // fails instead of signing in again and hiding it (review P2-10).
  await ap.goto('/admin/sales')
  // The shell checks the session before rendering, and a placeholder has no re-login banner either, so both checks below
  // must be made on the real page: on 6 Dec 2026 this read the placeholder and then waited 20 s for a row that never came.
  await pageReady(ap)
  await expect(ap.getByRole('button', { name: 'تسجيل الدخول مجددًا' }), 'the session renewed on its own: no fresh sign-in banner on a normal navigation').toHaveCount(0, { timeout: 15_000 })
  await expect(ap.getByRole('button', { name: 'تفاصيل' }).first()).toBeVisible({ timeout: 20_000 })
  await ap.getByRole('button', { name: 'تفاصيل' }).first().click()
  await ap.getByRole('dialog').getByText('عرض المزيد').click()
  await ap.getByRole('link', { name: 'سجل الفاتورة والطباعة' }).click()
  await ap.waitForURL(/\/admin\/sales\/[0-9a-f-]{36}$/)
  await expect(ap.getByText('تفاصيل الفاتورة').first()).toBeVisible({ timeout: 15_000 })
  await expect(ap.getByText('سعر الوحدة').first()).toBeVisible()
  await shot(ap, '16-admin-sale-detail')
  expect(problems).toEqual([])
})
