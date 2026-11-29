import { expect, test, type Page } from '@playwright/test'

// Decision (owner, reversing the earlier one): staff do NOT see drawer money. Expected cash, opening balance and the drawer
// movements are Admin only (blind count at close). The Admin still sees the expected cash and it follows an expense.
// Real API, throwaway DB (CI only).
const pw = process.env.E2E_PASSWORD ?? ''
const API = 'http://localhost:5153'
const H = { 'X-GHOST-Request': '1' }

async function login(page: Page, user: string) {
  await page.goto('/')
  await page.getByPlaceholder('اسم المستخدم').fill(user)
  await page.getByPlaceholder('كلمة المرور').fill(pw)
  await page.getByRole('button', { name: 'تسجيل الدخول' }).click()
}
const fmt = (n: number) => `${new Intl.NumberFormat('ar-EG-u-nu-latn').format(n)} ج.م`

test('staff are blind to drawer cash; the admin sees it and it follows an expense', async ({ page, request }) => {
  test.setTimeout(120_000)
  const tok = async (u: string) => (await (await request.post(`${API}/api/auth/login`, { data: { username: u, password: pw }, headers: H })).json()).accessToken as string
  const A = { Authorization: `Bearer ${await tok('e2e_admin')}` }
  const S = { Authorization: `Bearer ${await tok('e2e_staff')}` }
  await request.post(`${API}/api/business-days`, { data: { businessDate: new Date().toISOString().slice(0, 10) }, headers: A })
  let cur = await request.get(`${API}/api/shifts/current`, { headers: S })
  if (cur.status() !== 200) {
    const day = await (await request.get(`${API}/api/business-days/current`, { headers: S })).json()
    const me = (await (await request.get(`${API}/api/users?pageSize=50`, { headers: A })).json()).items.find((u: { userName: string }) => u.userName === 'e2e_staff')
    expect((await request.post(`${API}/api/business-days/${day.id}/shifts`, { data: { staffUserId: me.id, openingCash: 500 }, headers: S })).status()).toBeLessThan(300)
    cur = await request.get(`${API}/api/shifts/current`, { headers: S })
  }
  const shift = await cur.json()
  const cashOf = async () => (await (await request.get(`${API}/api/shifts/${shift.id}/cash`, { headers: A })).json()).expectedCash as number

  // API: staff cannot read the drawer, and their own shift record carries no cash figures
  expect((await request.get(`${API}/api/shifts/${shift.id}/cash`, { headers: S })).status(), 'staff are refused the drawer').toBe(403)
  expect(shift.openingCash).toBe(0)
  expect(shift.expectedCash).toBe(0)

  // UI: no drawer panel on the staff shift screen
  await login(page, 'e2e_staff')
  await expect(page.getByText('E2E Staff').first()).toBeVisible()
  await page.getByText('شيفتي').first().click()
  await expect(page.getByRole('heading', { name: /الشيفت الحالي/ })).toBeVisible()
  await expect(page.getByTestId('drawer-summary')).toHaveCount(0)
  await expect(page.getByTestId('expected-cash')).toHaveCount(0)
  await expect(page.getByText('رصيد الافتتاح:')).toHaveCount(0)
  await expect(page.getByText('حركة الدرج')).toHaveCount(0)
  await page.screenshot({ path: 'test-results/zz6-staff-blind.png', fullPage: true })

  // Admin still sees the expected cash and it follows an expense
  const before = await cashOf()
  const r = await request.post(`${API}/api/shifts/${shift.id}/cash/expenses`, { headers: S, data: { amount: 7, category: 'اختبار', reason: 'مصروف اختبار', idempotencyKey: 'zz6-' + Date.now() } })
  expect(r.status()).toBeLessThan(300)
  expect(await cashOf()).toBe(before - 7)
})
