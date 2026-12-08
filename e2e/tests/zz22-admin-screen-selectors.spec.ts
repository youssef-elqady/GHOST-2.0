import { expect, test } from '@playwright/test'
import { adminPage } from './support/helpers'

// Four admin screens carried no data-testid at all, so automation could only address them by Arabic label, and a copy
// change would break it. They carry stable ids now. This spec proves each id exists AND that the control behind it is
// wired: it is not a walk, and it changes nothing on the server.
test('the four screens that had no selectors: each id is present and the control behind it works', async ({ browser }) => {
  test.setTimeout(120_000)
  const { ctx, page } = await adminPage(browser)

  // 1. Audit log. The table is populated by earlier activity, and the action filter really re-queries: choosing one
  //    action narrows the rows to that action.
  await page.goto('/admin/audit-logs')
  await expect(page.getByTestId('audit-page')).toBeVisible()
  const rows = page.getByTestId('audit-row')
  await expect(rows.first(), 'the audit trail has rows to filter').toBeVisible()
  const before = await rows.count()
  // Filter by an action the trail actually holds, read off the rows: choosing an action with no entries proves nothing
  // about the filter, and that is exactly what the first version of this spec got wrong.
  const actionLabel = (await rows.first().locator('td').nth(2).innerText()).trim()
  const action = page.getByTestId('audit-action')
  await action.selectOption({ label: actionLabel })
  await expect.poll(async () => rows.count(), { message: `the filter returns the rows of ${actionLabel}` }).toBeGreaterThan(0)
  const shown = await rows.evaluateAll((els) => els.map((e) => (e as HTMLElement).innerText))
  expect(shown.length, 'the filter never returns more rows than the unfiltered trail').toBeLessThanOrEqual(before)
  for (const text of shown) expect(text, `every row shown is ${actionLabel}`).toContain(actionLabel)
  // Page one cannot go back, which proves the pager is bound to the page it is showing.
  await expect(page.getByTestId('audit-prev')).toBeDisabled()

  // 2. Users. A duplicate staff account is refused on the screen, and no second row appears.
  await page.goto('/admin/users-roles')
  await expect(page.getByTestId('users-page')).toBeVisible()
  const staffRow = page.locator('[data-testid="users-row"][data-user-name="e2e_staff"]')
  await expect(staffRow, 'the seeded staff account is listed').toHaveCount(1)
  await page.getByTestId('users-create-username').fill('e2e_staff')
  await page.getByTestId('users-create-fullname').fill('E2E Staff duplicate')
  await page.getByTestId('users-create-password').fill('E2e!Passw0rd123')
  await page.getByTestId('users-create-submit').click()
  await expect(page.getByTestId('users-create-error'), 'a duplicate user is refused with a message on the screen').toBeVisible()
  await expect(staffRow, 'the refusal creates no second row').toHaveCount(1)

  // 3. Settings. A setting's save button is off until its value actually changes, so the screen cannot write a no-op.
  await page.goto('/admin/settings')
  await expect(page.getByTestId('settings-page')).toBeVisible()
  const settingRow = page.getByTestId('settings-row').first()
  const key = await settingRow.getAttribute('data-setting-key')
  expect(key, 'each settings row names its key').toBeTruthy()
  const save = page.getByTestId(`settings-save-${key}`)
  await expect(save, 'nothing to save until the value changes').toBeDisabled()
  const input = page.getByTestId(`settings-input-${key}`)
  const current = await input.inputValue()
  await input.fill(String(Number(current || '0') + 1))
  await expect(save, 'an edited setting can be saved').toBeEnabled()
  await input.fill(current)
  await expect(save, 'reverting the value turns saving off again').toBeDisabled()

  // 4. Devices. The create form validates on the screen: a name with no category and no rate creates nothing.
  await page.goto('/admin/devices')
  await expect(page.getByTestId('devices-manager')).toBeVisible()
  await page.getByTestId('devices-add-toggle').click()
  await expect(page.getByTestId('devices-create-form')).toBeVisible()
  const deviceName = `جهاز بلا سعر ${Date.now().toString().slice(-6)}`
  await page.getByTestId('devices-create-name').fill(deviceName)
  await page.getByTestId('devices-create-submit').click()
  await expect(page.locator(`[data-testid="devices-row"][data-device-name="${deviceName}"]`), 'a device with no rate is not created').toHaveCount(0)
  await expect(page.getByTestId('devices-create-form'), 'the form stays open with its complaint').toBeVisible()

  await ctx.close()
})
