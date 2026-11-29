import { expect, test } from '@playwright/test'
import { adminPage, adminRoutes, latinWords, staffNavs, staffPage, visibleText } from './support/helpers'

// Arabic-only copy sweep: every admin and staff screen must show no Latin word (brand and seeded names are allowed, see helpers).
test('admin screens show Arabic copy only', async ({ browser }) => {
  test.setTimeout(180_000)
  const { page } = await adminPage(browser)
  const found: string[] = []
  for (const r of adminRoutes) {
    await page.goto('/admin' + r)
    await page.waitForLoadState('networkidle')
    const w = latinWords(await visibleText(page))
    if (w.length) found.push(`/admin${r}: ${w.join(', ')}`)
  }
  expect(found, 'Latin words on screen').toEqual([])
})

test('staff screens show Arabic copy only', async ({ browser }) => {
  test.setTimeout(120_000)
  const { page } = await staffPage(browser)
  const found: string[] = []
  for (const n of staffNavs) {
    await page.getByRole('button', { name: new RegExp(n) }).first().click()
    await page.waitForLoadState('networkidle')
    const w = latinWords(await visibleText(page))
    if (w.length) found.push(`${n}: ${w.join(', ')}`)
  }
  expect(found, 'Latin words on screen').toEqual([])
})

test('page language and direction are Arabic and RTL', async ({ page }) => {
  await page.goto('/')
  await expect(page.locator('html')).toHaveAttribute('lang', 'ar')
  await expect(page.locator('html')).toHaveAttribute('dir', 'rtl')
})
