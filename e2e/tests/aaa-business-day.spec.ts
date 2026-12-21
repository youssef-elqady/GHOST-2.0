import { expect, test } from '@playwright/test'

// First spec to run on a fresh database: no business day yet. The admin opens it from the overview.
const pw = process.env.E2E_PASSWORD ?? ''
test('from a clean state: admin adds a device with rates, staff is told why, staff opens the shift with no admin action, the day opens by itself', async ({ page, browser }) => {
  test.setTimeout(90_000)
  const problems: string[] = []
  page.on('pageerror', (e) => problems.push(e.message))
  page.on('response', (r) => { if (r.url().includes('/api/') && r.status() >= 400 && r.status() !== 401 && !(r.status() === 404 && /\/current$/.test(new URL(r.url()).pathname))) problems.push(`${r.status()} ${new URL(r.url()).pathname}`) })
  await page.goto('/admin/login')
  await page.getByPlaceholder('اسم المستخدم').fill('e2e_admin'); await page.getByPlaceholder('كلمة المرور').fill(pw)
  await page.getByRole('button', { name: 'تسجيل الدخول' }).click(); await page.waitForURL(/\/admin$/)
  const card = page.getByTestId('business-day')
  // device created through the Devices form, with a rate
  await page.goto('/admin/devices')
  await page.getByRole('button', { name: 'إضافة جهاز', exact: true }).click() // the add form is collapsed by design
  await page.getByLabel('اسم الجهاز').fill('جهاز 3'); await page.getByLabel('الفئة').fill('عادي')
  // The rate fields are addressed by their stable ids, not by their Arabic label: the label is display copy and can
  // be reworded (the play-type vocabulary is being unified), the id cannot.
  await page.getByTestId('devices-create-single').fill('30'); await page.getByTestId('devices-create-multi').fill('40')
  await page.getByRole('button', { name: 'إنشاء الجهاز' }).click()
  await expect(page.getByText(/تم إنشاء الجهاز/)).toBeVisible()
  await page.screenshot({ path: 'test-results/bd-0-device-created.png', fullPage: true })
  // staff: no day, no shift -> a clear reason with a link, no dead button
  const sc = await browser.newContext(); const sp = await sc.newPage()
  await sp.goto('/'); await sp.getByPlaceholder('اسم المستخدم').fill('e2e_staff'); await sp.getByPlaceholder('كلمة المرور').fill(pw)
  await sp.getByRole('button', { name: 'تسجيل الدخول' }).click()
  await sp.getByRole('button', { name: /الأجهزة والجلسات/ }).first().click(); await sp.waitForTimeout(1500)
  await sp.getByRole('button', { name: /جهاز 3/ }).first().click()
  await expect(sp.getByTestId('start-blocked')).toContainText('فتح شيفتك')
  await sp.screenshot({ path: 'test-results/bd-0b-staff-start-blocked.png' })
  await sp.getByRole('button', { name: /افتح شيفتك أولًا/ }).click()
  await expect(sp.getByRole('heading', { name: 'فتح شيفت' })).toBeVisible()
  await sp.screenshot({ path: 'test-results/bd-0c-staff-open-shift-screen.png' })
  // no admin action needed: opening the shift opens the day by itself.
  // Opening takes no typing at all (owner, 19:13), and since the blind-close rule (owner, 5 Dec 2026) the line states the
  // amount the shift opens with, never the expected drawer figure. Both halves are asserted: the new line is there, the
  // old "الدرج فيه" line is gone, and there is no cash input at all.
  await expect(sp.getByTestId('opening-drawer')).toContainText('افتح شيفتك بـ')
  await expect(sp.getByTestId('opening-drawer')).not.toContainText('الدرج فيه')
  await expect(sp.getByLabel(/رصيد الافتتاح/)).toHaveCount(0)
  await expect(sp.locator('input[inputmode="decimal"]')).toHaveCount(0)
  await sp.getByRole('button', { name: 'فتح الشيفت' }).click()
  await expect(sp.getByRole('heading', { name: 'إغلاق الشيفت' })).toBeVisible({ timeout: 15_000 })
  await sp.screenshot({ path: 'test-results/bd-0d-staff-shift-open.png' })
  await sp.getByRole('button', { name: /الأجهزة والجلسات/ }).first().click(); await sp.waitForTimeout(1200)
  await sp.getByRole('button', { name: /جهاز 3/ }).first().click()
  await expect(sp.getByTestId('start-blocked')).toHaveCount(0)
  await sp.screenshot({ path: 'test-results/bd-0e-staff-can-start.png' })
  await page.goto('/admin')
  await expect(card).toContainText('يوم العمل مفتوح')
  await page.screenshot({ path: 'test-results/bd-2-admin-sees-open-day.png' })
  await page.goto('/admin/shifts')
  await expect(page.getByTestId('business-day')).toContainText('يوم العمل مفتوح')
  expect(problems).toEqual([])
})
