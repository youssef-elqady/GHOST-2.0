import { expect, test, type Page } from '@playwright/test'

// Admin creates a Staff account in the UI; that person logs in, is forced to change the password, and works.
// Then the Admin resets the password and deactivates the account. Real API, throwaway DB.
const adminPassword = process.env.E2E_PASSWORD ?? ''
const suffix = String(Date.now()).slice(-6)
const staffName = `staff_${suffix}`
const initial = `Init-${suffix}-Aa1!x`
const changed = `Changed-${suffix}-Bb2@y`
const reset = `Reset-${suffix}-Cc3#z`

async function signIn(page: Page, start: string, user: string, password: string) {
  await page.goto(start)
  await page.getByPlaceholder('اسم المستخدم').fill(user)
  await page.getByPlaceholder('كلمة المرور').fill(password)
  await page.getByRole('button', { name: 'تسجيل الدخول' }).click()
}

test.describe.serial('staff account lifecycle', () => {
  test('admin creates a staff user; staff must change the initial password, then reaches the operations screen', async ({ page, browser }) => {
    await signIn(page, '/admin/login', 'e2e_admin', adminPassword)
    await page.waitForURL(/\/admin$/)
    await page.goto('/admin/users-roles')
    const form = page.getByRole('form', { name: 'إضافة موظف' })
    await form.getByLabel('اسم المستخدم').fill(staffName)
    await form.getByLabel('الاسم الكامل').fill('موظف اختبار')
    await form.getByLabel('كلمة المرور المبدئية').fill(initial)
    await form.getByRole('button', { name: 'إنشاء' }).click()
    await expect(page.getByRole('status')).toContainText('تم إنشاء حساب الموظف')
    await expect(page.getByRole('row', { name: new RegExp(staffName) })).toContainText('مطلوب')

    const staff = await (await browser.newContext()).newPage()
    await signIn(staff, '/', staffName, initial)
    await expect(staff.getByRole('heading', { name: 'تغيير كلمة المرور' })).toBeVisible()
    await staff.getByLabel('كلمة المرور الجديدة').fill(changed)
    await staff.getByRole('button', { name: 'حفظ كلمة المرور' }).click()
    await expect(staff.getByRole('button', { name: 'حفظ كلمة المرور' })).toHaveCount(0)
    await staff.screenshot({ path: 'test-results/staff-after-first-login.png', fullPage: true })
  })

  test('admin resets the staff password, then deactivates the account; login stops working', async ({ page, browser }) => {
    await signIn(page, '/admin/login', 'e2e_admin', adminPassword)
    await page.waitForURL(/\/admin$/)
    await page.goto('/admin/users-roles')
    const row = page.getByRole('row', { name: new RegExp(staffName) })
    await row.getByRole('button', { name: 'تغيير كلمة المرور' }).click()
    await page.getByLabel(`كلمة مرور جديدة لـ ${staffName}`).fill(reset)
    await page.getByRole('button', { name: 'حفظ', exact: true }).click()
    await expect(page.getByRole('status')).toContainText('تم تغيير كلمة المرور')

    const old = await (await browser.newContext()).newPage()
    await signIn(old, '/', staffName, changed)
    await expect(old.locator('.admin-login-error')).toBeVisible()

    page.once('dialog', (d) => void d.accept())
    await page.getByRole('row', { name: new RegExp(staffName) }).getByRole('button', { name: 'إيقاف' }).click()
    await page.getByTestId('confirm-yes').click() // in-app confirmation replaced the browser's native box
    await expect(page.getByRole('status')).toContainText('تم إيقاف الحساب')
    const blocked = await (await browser.newContext()).newPage()
    await signIn(blocked, '/', staffName, reset)
    await expect(blocked.locator('.admin-login-error')).toBeVisible()
  })
})
