import { expect, test } from '@playwright/test'
import { API, adminPage, openShiftWithDrawer, pw, settle } from './support/helpers'

// Owner, 3 Dec 23:56: the admin needs several windows at once, and the real risk is the same record edited in two windows.
// The balance is read when the page loads, so a second window can be looking at an old remaining. The payment carries the
// remaining it was made against, the server refuses when the balance moved, and the window says so in Arabic. Nothing is
// deducted and no cash moves. This spec proves that with two real pages on the same person, side by side.
const H = { 'X-GHOST-Request': '1' }

test('a payment from a window that was left open is refused, and the other window can pay', async ({ browser, request }) => {
  test.setTimeout(180_000)
  const login = async (u: string) => (await (await request.post(`${API}/api/auth/login`, { data: { username: u, password: pw }, headers: H })).json()).accessToken as string
  const A = { Authorization: `Bearer ${await login('e2e_admin')}`, ...H }
  const S = { Authorization: `Bearer ${await login('e2e_staff')}`, ...H }

  await request.post(`${API}/api/business-days`, { data: { businessDate: new Date().toISOString().slice(0, 10) }, headers: A })
  const cur = await request.get(`${API}/api/shifts/current`, { headers: S })
  if (cur.status() !== 200) await openShiftWithDrawer(request, S, A)
  const shift = await (await request.get(`${API}/api/shifts/current`, { headers: S })).json() as { id: string }
  const cashOf = async () => (await (await request.get(`${API}/api/shifts/${shift.id}/cash`, { headers: A })).json()).expectedCash as number

  const person = `نافذتين ${Date.now().toString().slice(-6)}`
  expect((await request.post(`${API}/api/manual-debts`, { headers: A, data: { debtorName: person, amount: 100, reason: 'دين نافذتين', idempotencyKey: `zz17-m-${Date.now()}` } })).status(), 'the debt to pay').toBe(201)
  const key = ((await (await request.get(`${API}/api/debts/people?search=${encodeURIComponent(person)}`, { headers: A })).json()) as { key: string; name: string }[]).find((p) => p.name === person)!.key

  const one = await adminPage(browser)
  const two = await adminPage(browser)
  try {
    for (const p of [one.page, two.page]) {
      await p.goto(`/admin/debts/${encodeURIComponent(key)}`)
      await settle(p)
      await expect(p.getByTestId('person-remaining')).toContainText('100')
    }

    // Window two pays 30 first, so the remaining on screen in window one is now old.
    await two.page.getByLabel('مبلغ السداد').fill('30')
    await two.page.getByRole('button', { name: 'تسجيل السداد' }).click()
    await expect(two.page.getByTestId('payment-applied')).toBeVisible()
    await expect(two.page.getByTestId('person-remaining')).toContainText('70')

    // Window one still shows 100 and tries to pay it. The server refuses, nothing is deducted, no cash moves.
    const before = await cashOf()
    await expect(one.page.getByTestId('person-remaining'), 'the old window still shows the old number').toContainText('100')
    await one.page.getByLabel('مبلغ السداد').fill('50')
    await one.page.getByRole('button', { name: 'تسجيل السداد' }).click()
    await expect(one.page.locator('.admin-login-error'), 'the window says the balance moved').toContainText('الرصيد اتغير في نافذة تانية')
    expect(await cashOf(), 'a refused payment moves no cash').toBe(before)

    // The person still owes 70, and the second payment did land once.
    const people = (await (await request.get(`${API}/api/debts/people?search=${encodeURIComponent(person)}`, { headers: A })).json()) as { name: string; remaining: number }[]
    expect(people.find((p) => p.name === person)?.remaining, 'exactly one payment of 30 landed').toBe(70)

    await settle(one.page)
    await one.page.screenshot({ path: 'test-results/zz17-window-one-refused.png', fullPage: true })
    await two.page.screenshot({ path: 'test-results/zz17-window-two-paid.png', fullPage: true })
  } finally {
    await one.ctx.close()
    await two.ctx.close()
  }
})
