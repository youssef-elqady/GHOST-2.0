import { expect, test } from '@playwright/test'

// First spec to run on a fresh database: no business day yet. The admin opens it from the overview.
const pw = process.env.E2E_PASSWORD ?? ''
test('admin opens the business day from the overview', async ({ page }) => {
  const problems: string[] = []
  page.on('pageerror', (e) => problems.push(e.message))
  page.on('response', (r) => { if (r.url().includes('/api/') && r.status() >= 400 && r.status() !== 401 && !(r.status() === 404 && /\/current$/.test(new URL(r.url()).pathname))) problems.push(`${r.status()} ${new URL(r.url()).pathname}`) })
  await page.goto('/admin/login')
  await page.getByPlaceholder('اسم المستخدم').fill('e2e_admin'); await page.getByPlaceholder('كلمة المرور').fill(pw)
  await page.getByRole('button', { name: 'تسجيل الدخول' }).click(); await page.waitForURL(/\/admin$/)
  const card = page.getByTestId('business-day')
  await expect(card).toContainText('لا يوجد يوم عمل مفتوح')
  await page.screenshot({ path: 'test-results/bd-1-closed.png' })
  await card.getByRole('button', { name: 'فتح يوم عمل اليوم' }).click()
  await expect(card).toContainText('يوم العمل مفتوح')
  await page.screenshot({ path: 'test-results/bd-2-open.png' })
  await page.goto('/admin/shifts')
  await expect(page.getByTestId('business-day')).toContainText('يوم العمل مفتوح')
  expect(problems).toEqual([])
})
