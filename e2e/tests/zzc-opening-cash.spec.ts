import { expect, test, type Page } from '@playwright/test'
import { API, pw, staffPage, settle } from './support/helpers'

// Owner's rule (3 Dec 2026): a shift opens with the cash the previous shift closed with. Less than that, the drawer does
// not have it; more than that, the person is opening with money that is not in the drawer. Real API, throwaway DB (CI only).
const H = { 'X-GHOST-Request': '1' }

test('the shift screen refuses an opening that does not match what the drawer holds', async ({ browser, request }) => {
  test.setTimeout(180_000)
  const admin = { Authorization: `Bearer ${(await (await request.post(`${API}/api/auth/login`, { data: { username: 'e2e_admin', password: pw }, headers: H })).json()).accessToken}`, ...H }
  const staff = { Authorization: `Bearer ${(await (await request.post(`${API}/api/auth/login`, { data: { username: 'e2e_staff', password: pw }, headers: H })).json()).accessToken}`, ...H }

  // Make sure the venue's drawer number is known: close whatever is open with a counted 500, so the next opening must be 500.
  await request.post(`${API}/api/business-days`, { data: { businessDate: new Date().toISOString().slice(0, 10) }, headers: admin })
  const cur = await request.get(`${API}/api/shifts/current`, { headers: staff })
  if (cur.status() === 200) {
    const open = await cur.json()
    await request.post(`${API}/api/business-days/${open.businessDayId}/shifts/${open.id}/close`, { headers: staff, data: { actualCash: 500, deficitOnMe: false } })
  }
  const expected = await (await request.get(`${API}/api/shifts/expected-opening`, { headers: staff })).json()
  expect(expected.amount, 'the drawer holds the previous closing cash').toBe(500)

  // The API refuses both wrong numbers, and the message carries the real drawer number.
  const day = await (await request.get(`${API}/api/business-days/current`, { headers: staff })).json()
  const me = (await (await request.get(`${API}/api/users?pageSize=50`, { headers: admin })).json()).items.find((u: { userName: string }) => u.userName === 'e2e_staff')
  const low = await request.post(`${API}/api/business-days/${day.id}/shifts`, { headers: staff, data: { staffUserId: me.id, openingCash: 400 } })
  expect(low.status(), 'less than the drawer is refused').toBe(400)
  expect((await low.json()).error).toContain('The drawer holds 500.00')
  const high = await request.post(`${API}/api/business-days/${day.id}/shifts`, { headers: staff, data: { staffUserId: me.id, openingCash: 600 } })
  expect(high.status(), 'more than the drawer is refused').toBe(400)
  expect((await high.json()).error).toContain('The drawer holds less than that')

  // The screen shows both messages in Arabic with the real number, and cannot submit.
  const { ctx, page } = await staffPage(browser) as { ctx: { close: () => Promise<void> }; page: Page }
  try {
    await page.getByText('شيفتي').first().click()
    await expect(page.getByRole('heading', { name: /الشيفت الحالي/ })).toBeVisible()
    const input = page.getByLabel(/رصيد الافتتاح/)
    await input.fill('400')
    await expect(page.getByTestId('opening-cash-mismatch')).toContainText('الدرج فيه 500')
    await expect(page.getByRole('button', { name: 'فتح الشيفت' })).toBeDisabled()
    await page.screenshot({ path: 'test-results/zzc-opening-less.png', fullPage: true })
    await input.fill('600')
    await expect(page.getByTestId('opening-cash-mismatch')).toContainText('راجع اللي معاك في الدرج')
    await expect(page.getByRole('button', { name: 'فتح الشيفت' })).toBeDisabled()
    await page.screenshot({ path: 'test-results/zzc-opening-more.png', fullPage: true })
    await settle(page)
    await input.fill('500')
    await expect(page.getByTestId('opening-cash-mismatch')).toHaveCount(0)
    await expect(page.getByRole('button', { name: 'فتح الشيفت' })).toBeEnabled()
  } finally { await ctx.close() }
})
