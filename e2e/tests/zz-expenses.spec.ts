import { expect, test } from '@playwright/test'

// Expenses, fixed salaries and staff consumption: the admin records money going out and what staff take,
// and the salary page shows every deduction against the person.
const pw = process.env.E2E_PASSWORD ?? ''

test('admin records an expense, sets a fixed salary, and logs what a staff member took', async ({ page }) => {
  test.setTimeout(120_000)
  const problems: string[] = []
  page.on('pageerror', (e) => problems.push(e.message))
  page.on('response', (r) => {
    const path = new URL(r.url()).pathname
    if (path.startsWith('/api/') && r.status() >= 400 && r.status() !== 401 && !(r.status() === 404 && /\/current$/.test(path))) problems.push(`${r.status()} ${path}`)
  })

  await page.goto('/admin/login')
  await page.getByPlaceholder('اسم المستخدم').fill('e2e_admin')
  await page.getByPlaceholder('كلمة المرور').fill(pw)
  await page.getByRole('button', { name: 'تسجيل الدخول' }).click()
  await page.waitForURL(/\/admin$/)

  await page.goto('/admin/expenses')
  await expect(page.getByTestId('expense-totals')).toBeVisible()
  await expect(page.getByTestId('expense-totals')).toContainText('إجمالي المصروفات')
  await page.screenshot({ path: 'test-results/zz-expenses-0-page.png', fullPage: true })

  // 1) an expense paid from outside the drawer: it must not touch the shift drawer
  const marker = `E2E-${Date.now()}`
  await page.getByLabel('البند').selectOption({ label: 'كهرباء ومياه' })
  await page.getByLabel('المبلغ (ج.م)').fill('37.5')
  await page.getByLabel('مصدر الدفع').selectOption({ label: 'من برة الخزينة' })
  await page.getByLabel('ملاحظة').fill(marker)
  await page.getByRole('button', { name: /تسجيل المصروف/ }).click()
  await expect(page.getByText(/تم تسجيل المصروف/)).toBeVisible()
  await expect(page.getByTestId('expense-rows')).toContainText(marker)
  await expect(page.getByTestId('expense-rows')).toContainText('من برة')
  await page.screenshot({ path: 'test-results/zz-expenses-1-expense.png', fullPage: true })

  // reversing it puts the money back and leaves a visible reversal line
  const row = page.getByTestId('expense-rows').locator('tr', { hasText: marker })
  await row.getByRole('button', { name: 'عكس' }).click()
  await row.getByPlaceholder('سبب العكس').fill('اختبار')
  await row.getByRole('button', { name: 'تأكيد' }).click()
  await expect(page.getByText(/تم عكس المصروف/)).toBeVisible()
  await expect(page.getByTestId('expense-rows')).toContainText('عكس')

  // 2) a fixed monthly salary for the staff user, then the remaining amount is shown against the person
  await page.getByLabel('تعيين مرتب').selectOption({ index: 1 })
  await page.getByLabel('المبلغ').last().fill('3000')
  await page.getByRole('button', { name: 'حفظ المرتب' }).click()
  await expect(page.getByText(/تم تعيين المرتب الشهري/)).toBeVisible()
  await expect(page.getByTestId('salary-rows')).toContainText('3,000')
  await page.screenshot({ path: 'test-results/zz-expenses-2-salaries.png', fullPage: true })

  // 3) staff consumption at a real staff price: set 7.5 on the product, take 2, expect 15 charged and deducted
  // pick the product the sale spec stocked (it has stock); fall back to the first listed product
  const options = page.getByTestId('consumption-product').locator('option')
  const stocked = options.filter({ hasText: 'كولا اختبار' })
  const productName = ((await stocked.count()) > 0 ? await stocked.first().textContent() : await options.nth(1).textContent())?.trim() ?? ''
  expect(productName).not.toEqual('')
  await page.goto('/admin/products')
  await page.locator('article', { hasText: productName }).first().getByRole('button', { name: 'تفاصيل' }).click()
  const drawer = page.getByRole('dialog')
  await drawer.getByRole('button', { name: 'الستاف' }).click()
  await page.getByLabel(`سعر الستاف ${productName}`).fill('7.5')
  await page.getByRole('button', { name: 'حفظ', exact: true }).click()
  await expect(page.getByText(/تم حفظ سعر الستاف/)).toBeVisible()
  await drawer.getByText('عرض المزيد').click()
  await expect(drawer.getByTestId('product-staff-price')).toContainText('7.5')
  await page.screenshot({ path: 'test-results/zz-expenses-2b-staff-price.png', fullPage: true })

  await page.goto('/admin/expenses')
  await page.getByTestId('consumption-staff').selectOption({ index: 1 })
  await page.getByTestId('consumption-product').selectOption({ label: productName })
  await page.getByTestId('consumption-qty').fill('2')
  await page.getByRole('button', { name: 'تسجيل', exact: true }).click()
  await expect(page.getByText(/تم تسجيل اللي أخده الموظف/)).toBeVisible()
  const consumed = page.getByTestId('consumption-rows').locator('tr', { hasText: productName }).first()
  await expect(consumed).toContainText('7.5')
  await expect(consumed).toContainText('15')
  // the person's salary line: 3,000 minus the 15 taken
  const salaryRow = page.getByTestId('salary-rows').locator('tr', { hasText: 'E2E Staff' })
  await expect(salaryRow).toContainText('3,000')
  await expect(salaryRow).toContainText('2,985')
  await page.screenshot({ path: 'test-results/zz-expenses-3-consumption.png', fullPage: true })

  // the same amount shows up as a deduction on the person, never as a drawer expense
  await expect(page.getByTestId('expense-rows')).not.toContainText('استهلاك موظف')

  expect(problems, `unexpected failed requests: ${problems.join(', ')}`).toEqual([])
})
