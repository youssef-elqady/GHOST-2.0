import { expect, test } from '@playwright/test'

test('login backdrop: present, never blocks input, stops with reduced motion', async ({ page }) => {
  await page.goto('/admin/login')
  const b = page.getByTestId('ghost-backdrop')
  await expect(b).toHaveCount(1)
  expect(await b.evaluate((e) => getComputedStyle(e).pointerEvents)).toBe('none')
  await page.screenshot({ path: 'test-results/backdrop-light.png', fullPage: true })
  await page.getByPlaceholder('اسم المستخدم').fill('x') // input still reachable
  await expect(page.getByPlaceholder('اسم المستخدم')).toHaveValue('x')
  await page.emulateMedia({ reducedMotion: 'reduce' })
  expect(await page.locator('.ghost-glow').first().evaluate((e) => getComputedStyle(e).animationName)).toBe('none')
  await page.emulateMedia({ reducedMotion: 'no-preference', colorScheme: 'dark' })
  await page.screenshot({ path: 'test-results/backdrop-dark.png', fullPage: true })
})
