import { expect, test } from '@playwright/test'
import { adminPage, settle } from './support/helpers'

// Admin shifts list shows hours worked per shift and per employee; the suppliers table header is dark in dark mode.
test('shifts list shows hours per shift and per employee', async ({ browser }) => {
  const a = await adminPage(browser, 'dark')
  await a.page.goto('/admin/shifts'); await settle(a.page)
  await expect(a.page.getByTestId('staff-hours')).toBeVisible()
  const totals = await a.page.getByTestId('staff-hours-total').allTextContents()
  expect(totals.length).toBeGreaterThan(0)
  for (const t of totals) expect(t).toMatch(/(\d+ س|\d+ د|أقل من دقيقة)/)
  const durations = await a.page.getByTestId('shift-duration').allTextContents()
  expect(durations.length).toBeGreaterThan(0)
  for (const t of durations) expect(t).toMatch(/(\d+ س|\d+ د|أقل من دقيقة)/)
  await a.page.screenshot({ path: 'test-results/flow-zz7-shift-hours-dark.png', fullPage: true })
  await a.ctx.close()
})

test('dark mode: table header is not a light band', async ({ browser }) => {
  const a = await adminPage(browser, 'dark')
  for (const route of ['/admin/suppliers', '/admin/shifts']) {
    await a.page.goto(route); await settle(a.page)
    const bg = await a.page.locator('.admin-data-table th').first().evaluate((el) => getComputedStyle(el).backgroundColor)
    const [r, g, b] = (bg.match(/\d+(\.\d+)?/g) ?? ['255', '255', '255']).map(Number)
    expect((r + g + b) / 3, `${route} header background ${bg}`).toBeLessThan(110)
  }
  await a.page.goto('/admin/suppliers'); await settle(a.page)
  await a.page.screenshot({ path: 'test-results/flow-zz7-suppliers-dark.png', fullPage: true })
  await a.ctx.close()
})
