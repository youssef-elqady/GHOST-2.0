import { expect, test } from '@playwright/test'
import { staffPage, settle } from './support/helpers'

// New spec (addition). When the product list cannot load, the staff POS must say so in Arabic and must not look like an empty shop.
// The product request is made to fail inside the browser only; nothing is written to the API or the database.
test('staff POS shows a visible Arabic message when products fail to load', async ({ browser }) => {
  test.setTimeout(120_000)
  const { ctx, page } = await staffPage(browser)
  try {
    await page.route('**/api/products*', (route) => route.abort())
    await page.getByRole('button', { name: /الطلبات والمنتجات/ }).first().click()
    await settle(page)
    await expect(page.getByRole('alert').filter({ hasText: /تعذر/ }).first(), 'a visible error is shown').toBeVisible({ timeout: 15_000 })
    await page.screenshot({ path: 'test-results/zza-pos-load-error.png', fullPage: true })
  } finally {
    await ctx.close()
  }
})
