import { expect, test } from '@playwright/test'

// First spec to run on a fresh database: no business day yet. The admin opens it from the overview.
const pw = process.env.E2E_PASSWORD ?? ''
test('from a clean state: admin adds a device with rates, staff is blocked with a reason, admin opens the day', async ({ page, browser }) => {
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
  await page.getByLabel('اسم الجهاز').fill('جهاز 3'); await page.getByLabel('الفئة').fill('عادي')
  await page.getByLabel('سعر الساعة الفردية (ج.م)').first().fill('30'); await page.getByLabel('سعر الساعة المتعددة (ج.م)').first().fill('40')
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
  await expect(sp.getByText('لم يبدأ يوم العمل بعد').first()).toBeVisible()
  await sp.screenshot({ path: 'test-results/bd-0c-staff-day-not-started.png' })
  await page.goto('/admin')
  await expect(card).toContainText('لا يوجد يوم عمل مفتوح')
  await page.screenshot({ path: 'test-results/bd-1-closed.png' })
  await card.getByRole('button', { name: 'فتح يوم عمل اليوم' }).click()
  await expect(card).toContainText('يوم العمل مفتوح')
  await page.screenshot({ path: 'test-results/bd-2-open.png' })
  await page.goto('/admin/shifts')
  await expect(page.getByTestId('business-day')).toContainText('يوم العمل مفتوح')
  expect(problems).toEqual([])
})
