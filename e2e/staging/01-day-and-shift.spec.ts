import { expect, test } from '@playwright/test'
import { adminPage, pageReady } from '../tests/support/helpers'
import { theOneOpenShift } from './support/day'

/**
 * Step 1 of the accepted day: the venue is open, and the two people who look at the shift see different things.
 *
 * The day itself was opened by the setup project, so this step proves the state it left: exactly one open shift, the
 * cashier's own. The admin reads that shift with its money on it; the cashier reads the same shift and gets no figure
 * at all - not zero, not the opening - because the drawer is counted blind. A zero here would be a number he could
 * mistake for a real one.
 */
test('the day is open on one shift, and the cashier reads it without a money figure', async ({ browser, request }) => {
  const { shift, A } = await theOneOpenShift(request)

  // The cashier's own read: the shift, its state, and no money.
  expect(shift.status).toBe('Open')
  expect(shift.openingCash, 'the cashier must not receive the opening figure').toBeNull()
  expect(shift.expectedCash, 'the cashier must not receive the expected figure').toBeNull()
  expect(shift.actualCash).toBeNull()
  expect(shift.cashDifference).toBeNull()

  // The admin's read of the same shift: the money is there.
  const asAdmin = await (await request.get(`http://localhost:5153/api/shifts/${shift.id}`, { headers: A })).json() as
    { openingCash: number | null; expectedCash: number | null; status: string }
  expect(asAdmin.status).toBe('Open')
  expect(typeof asAdmin.openingCash).toBe('number')
  expect(typeof asAdmin.expectedCash).toBe('number')

  const { page: ap } = await adminPage(browser)
  await ap.goto('/admin/shifts')
  await pageReady(ap)
  await expect(ap.locator('body')).toContainText('مفتوح')
  await ap.screenshot({ path: 'test-results/staging-01-admin-shifts.png', fullPage: true })
})
