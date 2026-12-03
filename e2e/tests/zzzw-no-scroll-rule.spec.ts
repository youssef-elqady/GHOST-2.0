import { expect, test } from '@playwright/test'
import { API, pw } from './support/helpers'

// The owner's rule (3 Dec 23:46): a full screen with tabs, ordinary page scrolling allowed, but never sideways scrolling
// and never content hidden inside a panel that scrolls inside itself. No side panels or drawers: a detail view is a page.
const size = { width: 1366, height: 768 }
const adminRoutes = [
  '/admin', '/admin/sessions', '/admin/devices', '/admin/products', '/admin/catalog', '/admin/ingredients',
  '/admin/inventory', '/admin/suppliers', '/admin/sales', '/admin/debts', '/admin/special-prices', '/admin/workers',
  '/admin/employees', '/admin/shifts', '/admin/cash-reconciliation', '/admin/collections', '/admin/attendance',
  '/admin/tasks', '/admin/profit', '/admin/expenses', '/admin/reports', '/admin/audit-logs', '/admin/users-roles',
  '/admin/settings'
]

test('no admin screen hides content behind a scrollbar at 1366x768', async ({ page, request }) => {
  test.setTimeout(180_000)
  const login = await request.post(`${API}/api/auth/login`, { data: { username: 'e2e_admin', password: pw }, headers: { 'X-GHOST-Request': '1' } })
  const token = (await login.json()).accessToken as string
  await page.setViewportSize(size)
  await page.goto('/admin/login')
  await page.getByPlaceholder('اسم المستخدم').fill('e2e_admin')
  await page.getByPlaceholder('كلمة المرور').fill(pw)
  await page.getByRole('button', { name: 'تسجيل الدخول' }).click()
  await page.waitForURL(/\/admin$/)
  expect(token).toBeTruthy()

  const findings: string[] = []
  for (const route of adminRoutes) {
    await page.goto(route)
    await page.waitForLoadState('networkidle')
    // Sideways scrolling is never allowed anywhere.
    const sideways = await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth)
    if (sideways > 2) findings.push(`${route}: ${sideways}px sideways`)
    // Ordinary page scrolling is expected (his 23:46 clarification). What is not allowed: content hidden inside a small
    // panel that scrolls inside itself, so every card and panel must show all of its content.
    const scrollingCards = await page.evaluate(() => {
      const cards = Array.from(document.querySelectorAll('.panel, .ui-card')) as HTMLElement[]
      return cards.filter((c) => {
        const style = getComputedStyle(c)
        const scrollsInside = style.overflowY === 'auto' || style.overflowY === 'scroll'
        return scrollsInside && c.scrollHeight - c.clientHeight > 4
      }).length
    })
    if (scrollingCards > 0) findings.push(`${route}: ${scrollingCards} card(s) scroll inside`)
  }
  expect(findings, findings.join('\n')).toEqual([])
})

test('dialogs and drawers fit the screen at 1366x768', async ({ page, request }) => {
  test.setTimeout(180_000)
  const login = await request.post(`${API}/api/auth/login`, { data: { username: 'e2e_admin', password: pw }, headers: { 'X-GHOST-Request': '1' } })
  const token = (await login.json()).accessToken as string
  await page.setViewportSize(size)
  await page.goto('/admin/login')
  await page.getByPlaceholder('اسم المستخدم').fill('e2e_admin')
  await page.getByPlaceholder('كلمة المرور').fill(pw)
  await page.getByRole('button', { name: 'تسجيل الدخول' }).click()
  await page.waitForURL(/\/admin$/)
  expect(token).toBeTruthy()

  // The debt drawer: the one he photographed.
  await page.goto('/admin/debts')
  await page.waitForLoadState('networkidle')
  const detail = page.getByRole('button', { name: 'تفاصيل وسداد' }).first()
  if (await detail.count() > 0) {
    await detail.click()
    const drawerBody = page.locator('.drawer-body').first()
    await expect(drawerBody).toBeVisible()
    // A detail view is a full page now, not a narrow side panel: it uses the whole screen and the page scrolls normally.
    const drawerBox = await page.locator('.drawer').first().boundingBox()
    expect(drawerBox?.width ?? 0, 'the detail view uses the whole screen').toBeGreaterThanOrEqual(1200)
    expect(await drawerBody.evaluate((el) => el.scrollHeight - el.clientHeight), 'the detail view does not scroll inside itself').toBeLessThanOrEqual(2)
    await page.keyboard.press('Escape')
  }

  // The device dialog: the start-a-session card.
  await page.goto('/admin/devices')
  await page.waitForLoadState('networkidle')
  const modal = page.locator('.session-modal').first()
  if (await modal.count() > 0) {
    const box = await modal.boundingBox()
    expect(box?.width ?? 0, 'the dialog is a full page, not a small box').toBeGreaterThanOrEqual(900)
  }
})
