import { expect, test, type Page } from '@playwright/test'

// Browser end-to-end check against the real API and a throwaway SQL Server (CI only).
// A route passes only if it opens, shows no demo or unavailable marker, raises no page error and no failed API call.
const adminRoutes = [
  '/admin', '/admin/analytics', '/admin/audit-logs', '/admin/cash-reconciliation', '/admin/devices', '/admin/employees',
  '/admin/expenses', '/admin/inventory', '/admin/products', '/admin/profit', '/admin/reports', '/admin/sales', '/admin/sessions', '/admin/settings', '/admin/suppliers',
  '/admin/shifts', '/admin/users-roles',
]
const password = process.env.E2E_PASSWORD ?? ''

async function login(page: Page, username: string, start: string) {
  await page.goto(start)
  await page.getByPlaceholder('اسم المستخدم').fill(username)
  await page.getByPlaceholder('كلمة المرور').fill(password)
  await page.getByRole('button', { name: 'تسجيل الدخول' }).click()
}

function watch(page: Page) {
  const problems: string[] = []
  page.on('pageerror', (e) => problems.push('pageerror: ' + e.message))
  page.on('requestfailed', (r) => { if (r.url().includes('/api/') && !(r.failure()?.errorText ?? '').includes('ABORTED')) problems.push(`network failure ${r.method()} ${new URL(r.url()).pathname} ${r.failure()?.errorText}`) })
  page.on('response', (r) => { if (r.url().includes('/api/') && r.status() >= 400 && !(r.status() === 404 && /\/(shifts|business-days)\/current$/.test(new URL(r.url()).pathname))) problems.push(`${r.status()} ${r.request().method()} ${new URL(r.url()).pathname}`) })
  return problems
}

test('admin: every admin page opens on real data', async ({ page }) => {
  await login(page, 'e2e_admin', '/admin/login')
  await page.waitForURL(/\/admin$/)
  const problems = watch(page)
  for (const route of adminRoutes) {
    await page.goto(route)
    await page.waitForLoadState('networkidle')
    const body = await page.locator('body').innerText()
    expect.soft(body, `${route} shows demo/unavailable text`).not.toMatch(/توضيحي|Demo|غير متاح|\bAPI\b|endpoint|الذاكرة/)
    expect.soft(await page.locator('.admin-source--demo, .admin-source--unavailable').count(), `${route} demo badge`).toBe(0)
    await page.screenshot({ path: `test-results/admin-${route.replace(/\//g, '_')}.png`, fullPage: true })
  }
  expect(problems).toEqual([])
})

test('staff: login opens the operations screen', async ({ page }) => {
  await login(page, 'e2e_staff', '/')
  await page.waitForLoadState('networkidle')
  const problems = watch(page)
  await page.reload()
  await page.waitForLoadState('networkidle')
  await expect(page.getByRole('button', { name: /تسجيل الدخول/ })).toHaveCount(0)
  await page.screenshot({ path: 'test-results/staff-home.png', fullPage: true })
  expect(problems).toEqual([])
})
