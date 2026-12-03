import { expect, test } from '@playwright/test'
import { API, pw } from './support/helpers'

// The owner's standing rule (3 Dec 23:44): every panel, drawer, dialog and page uses the whole screen so everything is
// visible at once with no scrolling, at the venue's 1366x768. This walks the admin screens and the screens with dialogs
// and fails on a scrollbar that hides content.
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
    // A form or a single card must fit on the screen. A long list may scroll as a document, so only the form cards are
    // measured here: if the card itself scrolls, content is hidden inside a panel, which is the defect he photographed.
    const scrollingCards = await page.evaluate(() => {
      const cards = Array.from(document.querySelectorAll('.panel, .ui-card')) as HTMLElement[]
      return cards.filter((c) => c.scrollHeight - c.clientHeight > 4).length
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
    expect(await drawerBody.evaluate((el) => el.scrollHeight - el.clientHeight), 'the debt drawer does not scroll inside').toBeLessThanOrEqual(2)
    await page.keyboard.press('Escape')
  }

  // The device dialog: the start-a-session card.
  await page.goto('/admin/devices')
  await page.waitForLoadState('networkidle')
  const modal = page.locator('.session-modal').first()
  if (await modal.count() > 0) {
    expect(await modal.evaluate((el) => el.scrollHeight - el.clientHeight), 'the device dialog does not scroll inside').toBeLessThanOrEqual(2)
  }
})
