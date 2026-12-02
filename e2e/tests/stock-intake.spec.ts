import { expect, test } from '@playwright/test'

// Staff adds a NEW product inside stock intake and receives stock for it; Admin sees it waiting for a price.
const pw = process.env.E2E_PASSWORD ?? ''
const API = 'http://localhost:5153'
test('new product from stock intake, pending admin pricing', async ({ browser, request }) => {
  test.setTimeout(120_000)
  const problems: string[] = []
  const tok = async (u: string) => (await (await request.post(`${API}/api/auth/login`, { data: { username: u, password: pw }, headers: { 'X-GHOST-Request': '1' } })).json()).accessToken as string
  const S = { Authorization: `Bearer ${await tok('e2e_staff')}` }
  expect((await request.get(`${API}/api/shifts/current`, { headers: S })).status(), 'staff needs an open shift (opened by the earlier specs)').toBe(200)
  const sc = await browser.newContext(); const sp = await sc.newPage()
  const ac = await browser.newContext(); const ap = await ac.newPage()
  for (const p of [sp, ap]) { p.on('dialog', (d) => void d.accept()); p.on('pageerror', (e) => problems.push(e.message)); p.on('response', (r) => { if (r.url().includes('/api/') && r.status() >= 400 && r.status() !== 401 && !(r.status() === 404 && /\/current$/.test(new URL(r.url()).pathname))) problems.push(`${r.status()} ${new URL(r.url()).pathname}`) }) }
  await sp.goto('/')
  await sp.getByPlaceholder('اسم المستخدم').fill('e2e_staff'); await sp.getByPlaceholder('كلمة المرور').fill(pw)
  await sp.getByRole('button', { name: 'تسجيل الدخول' }).click()
  await sp.getByRole('button', { name: /توريد المخزون/ }).first().click()
  await sp.getByText('منتج جديد غير موجود في القائمة؟').click()
  const f = sp.getByRole('form', { name: 'منتج جديد' })
  await f.getByLabel('اسم المنتج').fill('شيبسي جديد'); await f.getByLabel('الفئة').selectOption('شيبسي')
  await sp.screenshot({ path: 'test-results/intake-1-new-product-form.png', fullPage: true })
  await f.getByRole('button', { name: 'إضافة المنتج' }).click()
  await expect(sp.getByText(/تمت إضافة المنتج/)).toBeVisible()
  await sp.getByLabel('الكمية').fill('6'); await sp.getByLabel('تكلفة الوحدة').fill('5'); await sp.getByLabel('رقم الفاتورة').fill('N-1')
  await sp.screenshot({ path: 'test-results/intake-2-new-product-selected.png', fullPage: true })
  await sp.getByRole('button', { name: 'تسجيل التوريد' }).click()
  await sp.waitForTimeout(1500)
  await sp.screenshot({ path: 'test-results/intake-3-received.png', fullPage: true })
  await ap.goto('/admin/login')
  await ap.getByPlaceholder('اسم المستخدم').fill('e2e_admin'); await ap.getByPlaceholder('كلمة المرور').fill(pw)
  await ap.getByRole('button', { name: 'تسجيل الدخول' }).click(); await ap.waitForURL(/\/admin$/)
  await ap.goto('/admin/products'); await ap.waitForTimeout(1500)
  await expect(ap.locator('article', { hasText: 'شيبسي جديد' }).first()).toContainText('بانتظار التسعير')
  await ap.screenshot({ path: 'test-results/intake-4-admin-products-pending.png', fullPage: true })
  expect(problems).toEqual([])
})
