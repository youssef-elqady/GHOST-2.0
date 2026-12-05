import { expect, test, type Page } from '@playwright/test'
import { adminPage, adminRoutes, staffNavs, staffPage, settle } from './support/helpers'

// Dark mode: forced through the saved theme, screenshots of every screen, readable body text, no overflow, and the toggle works.
async function check(page: Page, label: string, problems: string[]) {
  const r = await page.evaluate(() => {
    const lum = (c: string) => { const m = c.match(/\d+(\.\d+)?/g)?.map(Number) ?? [0, 0, 0]; const f = (v: number) => { v /= 255; return v <= 0.03928 ? v / 12.92 : ((v + 0.055) / 1.055) ** 2.4 }; return 0.2126 * f(m[0]) + 0.7152 * f(m[1]) + 0.0722 * f(m[2]) }
    const cs = getComputedStyle(document.body)
    const a = lum(cs.backgroundColor), b = lum(cs.color)
    const bgRoot = lum(getComputedStyle(document.documentElement).backgroundColor)
    const ratio = (Math.max(a, b) + 0.05) / (Math.min(a, b) + 0.05)
    return { dark: document.documentElement.classList.contains('dark'), ratio, bg: a, bgRoot, overflow: document.documentElement.scrollWidth - window.innerWidth }
  })
  if (!r.dark) problems.push(`${label}: dark class missing`)
  if (r.ratio < 4.5) problems.push(`${label}: body contrast ${r.ratio.toFixed(2)}`)
  if (r.overflow > 4) problems.push(`${label}: horizontal overflow ${r.overflow}px`)
}

test('dark mode: admin and staff screens', async ({ browser }) => {
  test.setTimeout(240_000)
  const problems: string[] = []
  const a = await adminPage(browser, 'dark')
  for (const r of adminRoutes) {
    await a.page.goto('/admin' + r); await settle(a.page)
    await a.page.screenshot({ path: `test-results/dark-admin-${r.replace(/\W/g, '') || 'home'}.png`, fullPage: true })
    await check(a.page, `admin${r}`, problems)
  }
  const s = await staffPage(browser, 'dark')
  for (const n of staffNavs) {
    await s.page.getByRole('button', { name: new RegExp(n) }).first().click(); await settle(s.page)
    await s.page.screenshot({ path: `test-results/dark-staff-${n.replace(/\s/g, '_')}.png`, fullPage: true })
    await check(s.page, `staff ${n}`, problems)
  }
  expect(problems).toEqual([])
})

// Owner, 5 Dec 2026: light is the default. A fresh browser (empty storage) paints light, dark is the opt-in toggle, and
// the choice survives a reload in both directions.
test('light is the default; the toggle switches to dark and back and remembers each choice', async ({ page }) => {
  await page.goto('/')
  expect(await page.evaluate(() => window.localStorage.getItem('ghost-theme') === null || window.localStorage.getItem('ghost-theme') === 'light'), 'nothing chose dark').toBe(true)
  await expect(page.locator('html'), 'fresh storage paints light').not.toHaveClass(/dark/)
  await page.getByRole('button', { name: 'تفعيل الوضع الداكن' }).first().click()
  await expect(page.locator('html')).toHaveClass(/dark/)
  await page.reload()
  await expect(page.locator('html'), 'dark is remembered').toHaveClass(/dark/)
  await page.getByRole('button', { name: 'تفعيل الوضع الفاتح' }).first().click()
  await expect(page.locator('html')).not.toHaveClass(/dark/)
  await page.reload()
  await expect(page.locator('html'), 'light is remembered').not.toHaveClass(/dark/)
})
