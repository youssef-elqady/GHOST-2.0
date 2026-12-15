import { expect, test } from '@playwright/test'
import { adminPage, pageReady } from '../tests/support/helpers'

/**
 * The day before anything is sold. This runs first, because an empty period can only be checked while the period really
 * is empty: after the first sale it would be checking a screen that has data on it.
 *
 * An empty period has to read as zeros and a sentence, never as an error and never as a blank screen, and a screen
 * that cannot reach the API has to say so in words the owner can act on.
 */
test('an empty period reads as zero, not as an error', async ({ browser }) => {
  const { page } = await adminPage(browser)
  await page.goto('/admin/reports')
  await pageReady(page)
  await expect(page.locator('body')).toContainText('لا توجد')
  await expect(page.locator('body')).not.toContainText('تعذر')
  await page.screenshot({ path: 'test-results/staging-07-empty-period.png', fullPage: true })
})

test('an API that is not answering is said in words, not a blank screen', async ({ browser }) => {
  const { page } = await adminPage(browser)
  await page.route('**/api/reports/profit**', (route) => route.abort('failed'))
  await page.goto('/admin/profit')
  await page.waitForLoadState('networkidle')
  // The screen keeps its frame and says the load failed; what it must never do is render as if there were no sales.
  await expect(page.locator('body')).toContainText(/تعذر|خطأ|فشل/)
  await page.screenshot({ path: 'test-results/staging-07-api-down.png', fullPage: true })
})
