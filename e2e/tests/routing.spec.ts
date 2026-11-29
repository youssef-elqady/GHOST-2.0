import { expect, test } from '@playwright/test'

// An admin who signs in on the staff entry goes to the admin dashboard; a staff account opening /admin is refused.
const pw = process.env.E2E_PASSWORD ?? ''
async function signIn(page: import('@playwright/test').Page, start: string, user: string) {
  await page.goto(start)
  await page.getByPlaceholder('اسم المستخدم').fill(user)
  await page.getByPlaceholder('كلمة المرور').fill(pw)
  await page.getByRole('button', { name: 'تسجيل الدخول' }).click()
}
test('admin on the staff entry lands on /admin', async ({ page }) => {
  await signIn(page, '/', 'e2e_admin')
  await page.waitForURL(/\/admin$/)
  await expect(page.getByText('نظرة عامة').first()).toBeVisible()
  await page.screenshot({ path: 'test-results/route-1-admin-from-staff-entry.png', fullPage: true })
})
test('staff opening /admin is silently sent to the staff screens', async ({ page }) => {
  await signIn(page, '/', 'e2e_staff')
  await expect(page.getByText('E2E Staff').first()).toBeVisible()
  await page.goto('/admin')
  await page.waitForURL((u) => u.pathname === '/', { timeout: 15_000 })
  await expect(page.getByText('E2E Staff').first()).toBeVisible()
  await expect(page.locator('body')).not.toContainText('للمدير فقط')
  await expect(page.locator('a[href^="/admin"]')).toHaveCount(0)
  await page.screenshot({ path: 'test-results/route-2-staff-redirected-home.png', fullPage: true })
})
