import { expect, test, type Page } from '@playwright/test'

// Staff see the expected drawer cash on "شيفتي" and it moves when cash leaves the drawer.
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

test('staff see the expected drawer cash and it follows an expense', async ({ page, request }) => {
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
  const cashOf = async () => (await (await request.get(`${API}/api/shifts/${shift.id}/cash`, { headers: S })).json()).expectedCash as number

  await login(page, 'e2e_staff')
  await expect(page.getByText('E2E Staff').first()).toBeVisible()
  await page.getByText('شيفتي').first().click()
  const before = await cashOf()
  await expect(page.getByTestId('expected-cash')).toHaveText(fmt(before))
  await page.screenshot({ path: 'test-results/zz6-expected-cash-before.png', fullPage: true })

  const r = await request.post(`${API}/api/shifts/${shift.id}/cash/expenses`, { headers: S, data: { amount: 7, category: 'اختبار', reason: 'مصروف اختبار', idempotencyKey: 'zz6-' + Date.now() } })
  expect(r.status()).toBeLessThan(300)
  const after = await cashOf()
  expect(after).toBe(before - 7)

  await page.reload()
  await page.getByText('شيفتي').first().click()
  await expect(page.getByTestId('expected-cash')).toHaveText(fmt(after))
  await page.getByText('حركة الدرج').click()
  await expect(page.getByText('مصروف اختبار').first()).toBeVisible()
  await page.screenshot({ path: 'test-results/zz6-expected-cash-after.png', fullPage: true })
})
