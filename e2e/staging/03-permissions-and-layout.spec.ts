import { expect, test } from '@playwright/test'
import { API, adminPage, pageReady, pw, staffPage } from '../tests/support/helpers'
import { theOneOpenShift } from './support/day'

/**
 * Step 3 of the accepted day: what a cashier may not reach, and how the screens read on the device the venue uses.
 *
 * The permission half is checked at the API, not only in the UI: a hidden button is not a rule. A staff token asking
 * for a shift that is not theirs must be refused (403), the same id from an admin must be answered as "not found",
 * and a cashier opening an admin screen must land on the login page rather than on the screen.
 */
test('a cashier cannot read a shift that is not theirs, and an admin is not refused', async ({ request }) => {
  const login = async (user: string) =>
    (await (await request.post(`${API}/api/auth/login`, { data: { username: user, password: pw }, headers: { 'X-GHOST-Request': '1' } })).json()).accessToken as string
  const A = { Authorization: `Bearer ${await login('e2e_admin')}` }
  const S = { Authorization: `Bearer ${await login('e2e_staff')}` }

  await theOneOpenShift(request)

  // An id that names nothing: staff is refused before the row is even looked up, admin is told it does not exist.
  const missing = '00000000-0000-0000-0000-000000000001'
  expect((await request.get(`${API}/api/shifts/${missing}`, { headers: S })).status()).toBe(403)
  expect((await request.get(`${API}/api/shifts/${missing}`, { headers: A })).status()).toBe(404)
})

test('an admin screen opened by a cashier lands on the login page', async ({ browser }) => {
  const { page } = await staffPage(browser)
  await page.goto('/admin/profit')
  await page.waitForLoadState('networkidle')
  await expect(page).toHaveURL(/\/admin\/login|\/$/)
  await page.screenshot({ path: 'test-results/staging-03-staff-on-admin-screen.png', fullPage: true })
})

test('the profit and reports screens read right-to-left with no sideways scroll on a phone', async ({ browser }) => {
  const { page } = await adminPage(browser)
  await page.setViewportSize({ width: 390, height: 844 })
  for (const route of ['/admin/profit', '/admin/reports']) {
    await page.goto(route)
    await pageReady(page)
    const dir = await page.evaluate(() => document.documentElement.getAttribute('dir'))
    expect(dir, `${route} must be right-to-left`).toBe('rtl')
    const overflow = await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth)
    expect(overflow, `${route} scrolls sideways on a 390px screen by ${overflow}px`).toBeLessThanOrEqual(1)
    await page.screenshot({ path: `test-results/staging-03-mobile-${route.split('/').pop()}.png`, fullPage: true })
  }
})
