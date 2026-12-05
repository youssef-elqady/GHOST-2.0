import { test, expect } from '@playwright/test'
import { adminPage, settle } from './support/helpers'

/**
 * The venue screen is 1920x1080 and must be perfect there; 1366x768 is the floor, and 1440x813, 1600x813 and 1280x720
 * must stay clean (owner, 5 Dec 2026). This spec measures the real rendered pages: document.scrollWidth against
 * clientWidth, the element that exceeds the viewport when one does, and a screenshot per width as an artifact.
 * It exists because the owner's own screenshot showed the shifts screen cut at 1440x813 with the finance submenu open.
 */
const widths: [number, number][] = [[1920, 1080], [1600, 813], [1440, 813], [1366, 768], [1280, 720]]
const screens = ['/admin/shifts', '/admin/expenses', '/admin/reports']

test('admin screens never overflow horizontally at the venue widths', async ({ browser }) => {
  test.setTimeout(600_000)
  const { ctx, page } = await adminPage(browser)
  const results: Array<{ w: number; path: string; scrollW: number; clientW: number; offenders: string[] }> = []

  for (const [w, h] of widths) {
    await page.setViewportSize({ width: w, height: h })
    for (const path of screens) {
      await page.goto(path)
      await settle(page)
      // The submenu is the state the owner screenshotted: المالية والتقارير open while the shifts screen is on.
      const group = page.locator('.admin-nav-group-head[data-group="money"]')
      if (await group.count()) {
        if ((await group.getAttribute('aria-expanded')) !== 'true') await group.click()
        await settle(page)
      }
      const measured = await page.evaluate(() => {
        const doc = document.documentElement
        const vw = window.innerWidth
        const offenders: string[] = []
        for (const el of Array.from(document.querySelectorAll('body *'))) {
          const rect = el.getBoundingClientRect()
          if (rect.width === 0) continue
          if (rect.right > vw + 1 || rect.left < -1) {
            const name = typeof el.className === 'string' && el.className ? `${el.tagName.toLowerCase()}.${el.className.trim().split(/\s+/).slice(0, 2).join('.')}` : el.tagName.toLowerCase()
            offenders.push(`${name} [${Math.round(rect.left)}..${Math.round(rect.right)}]`)
            if (offenders.length >= 5) break
          }
        }
        return { scrollW: doc.scrollWidth, clientW: doc.clientWidth, offenders }
      })
      results.push({ w, path, ...measured })
      await page.screenshot({ path: `test-results/layout-${path.replace(/[^a-z]+/gi, '-')}-${w}x${h}.png` })
    }
  }

  // Printed so the numbers are readable in the CI log, not only inside the assertion message.
  console.log(`LAYOUT ${JSON.stringify(results, null, 1)}`)
  await ctx.close()

  for (const r of results) {
    expect(r.scrollW, `${r.path} at ${r.w}px overflows: ${r.offenders.join(' | ') || 'no element named'}`).toBeLessThanOrEqual(r.clientW)
  }
})
