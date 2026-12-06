import { expect, test } from '@playwright/test'
import { pageReady } from './support/helpers'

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
  // The product box is a searchable list now: typing filters by name, Arabic-safe.
  await sp.getByLabel('الخامة أو المنتج', { exact: true }).fill('شيبسي')
  await expect(sp.getByTestId('intake-option').first()).toContainText('شيبسي جديد')
  await sp.getByTestId('intake-option').first().click()
  await sp.getByLabel('الكمية').fill('6'); await sp.getByLabel('تكلفة الوحدة').fill('5'); await sp.getByLabel('رقم الفاتورة').fill('N-1')
  await sp.screenshot({ path: 'test-results/intake-2-new-product-selected.png', fullPage: true })
  await sp.getByRole('button', { name: 'تسجيل التوريد' }).click()
  await sp.waitForTimeout(1500)
  await sp.screenshot({ path: 'test-results/intake-3-received.png', fullPage: true })
  await ap.goto('/admin/login')
  await ap.getByPlaceholder('اسم المستخدم').fill('e2e_admin'); await ap.getByPlaceholder('كلمة المرور').fill(pw)
  await ap.getByRole('button', { name: 'تسجيل الدخول' }).click(); await ap.waitForURL(/\/admin$/)
  await ap.goto('/admin/products'); await pageReady(ap)
  await expect(ap.locator('article', { hasText: 'شيبسي جديد' }).first()).toContainText('بانتظار التسعير')
  await ap.screenshot({ path: 'test-results/intake-4-admin-products-pending.png', fullPage: true })
  // A drink made from a recipe is never receivable (owner's question 20:15): the server refuses it and says why,
  // and it is not offered in the intake list at all.
  const A = { Authorization: `Bearer ${await tok('e2e_admin')}` }
  const ing = await (await request.post(`${API}/api/ingredients`, { headers: A, data: { name: 'خامة اختبار التوريد', unit: 'كجم' } })).json()
  const drink = await (await request.post(`${API}/api/products`, { headers: A, data: { name: 'مشروب محضر اختبار', category: 'مشروبات', unit: 'كوب', salePrice: 30 } })).json()
  expect((await request.put(`${API}/api/products/${drink.id}/recipe/${ing.id}`, { headers: A, data: { quantity: 1 } })).status(), 'recipe line').toBeLessThan(300)
  const shiftNow = await (await request.get(`${API}/api/shifts/current`, { headers: S })).json()
  const refused = await request.post(`${API}/api/stock-receipts`, { headers: S, data: { shiftId: shiftNow.id, supplierName: 'مورد', idempotencyKey: 'made-' + Date.now(), items: [{ productId: drink.id, quantity: 1, unitCost: 5 }] } })
  expect(refused.status(), 'a made drink is refused').toBe(400)
  expect((await refused.json()).error).toContain('prepared from its recipe')
  const receivable = await (await request.get(`${API}/api/products?receivable=true`, { headers: S })).json() as { name: string }[]
  expect(receivable.some((p) => p.name === 'مشروب محضر اختبار'), 'a made drink is not offered for intake').toBeFalsy()
  expect(receivable.some((p) => p.name === 'شيبسي جديد'), 'a plain product is offered').toBeTruthy()

  expect(problems).toEqual([])
})
