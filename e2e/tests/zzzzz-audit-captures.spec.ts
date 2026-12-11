import { expect, test } from '@playwright/test'
import { mkdirSync } from 'node:fs'
import { adminPage, pageReady } from './support/helpers'
import { seedAuditData } from './support/audit-seed'

// The owner's frontend audit (11 Dec 2026): products, inventory and devices, photographed at the five widths the shop
// and his laptop actually use, with real rows from a real API and a real database. The browser suite never photographed
// these three screens. Everything here is measurement: it writes screenshots into e2e/screenshots (the folder the
// workflow uploads and the only one that survives both passes) and prints the numbers the audit report quotes.
// No assertion on any existing screen's behaviour, and no application code is involved.
const VIEWPORTS = [
  { name: '1920x1080', width: 1920, height: 1080 },
  { name: '1536x864', width: 1536, height: 864 },
  { name: '1440x813', width: 1440, height: 813 },
  { name: '1366x768', width: 1366, height: 768 },
  { name: '1280x720', width: 1280, height: 720 },
]
const SCREENS = [
  { route: '/admin/products', slug: 'products' },
  { route: '/admin/inventory', slug: 'inventory' },
  { route: '/admin/devices', slug: 'devices' },
]

test('audit captures: products, inventory and devices at five widths', async ({ browser, request }) => {
  test.setTimeout(300_000)
  await seedAuditData(request)
  const { ctx, page } = await adminPage(browser)
  const problems: string[] = []
  page.on('pageerror', (e) => problems.push(`script: ${e.message}`))
  page.on('response', (r) => { if (r.status() >= 500 && r.url().includes('/api/')) problems.push(`${r.status()} ${new URL(r.url()).pathname}`) })
  mkdirSync('screenshots', { recursive: true })
  try {
    for (const screen of SCREENS) {
      for (const vp of VIEWPORTS) {
        await page.setViewportSize({ width: vp.width, height: vp.height })
        await page.goto(screen.route)
        await pageReady(page)
        const file = `screenshots/audit-${screen.slug}-${vp.name}`
        await page.screenshot({ path: `${file}.png` })
        await page.screenshot({ path: `${file}-full.png`, fullPage: true })
        const m = await page.evaluate(() => {
          const doc = document.documentElement
          const rows = Array.from(document.querySelectorAll('.calm-device-row, .admin-data-table tbody tr')) as HTMLElement[]
          const first = rows[0]
          // Every row, not just the first: a row that carries a second badge wraps its button onto a second line and is
          // taller, and measuring only row one reported a calm 78 on a screen that had wrapped rows further down
          // (owner's audit, 12 Dec 2026).
          const heights = rows.map((r) => Math.round(r.getBoundingClientRect().height))
          const firstHeight = first ? Math.round(first.getBoundingClientRect().height) : null
          // The filter bar above the rows is not one class across the screens: products uses .section-tabs, others use
          // role=tablist or .admin-table-tools. Report which selector matched, so a null says "no bar here" rather than
          // "wrong selector".
          const TOOLBARS = ['.section-tabs', '[role="tablist"]', '.admin-table-tools', '.admin-tabs', '.admin-filter-bar']
          const toolbarSelector = TOOLBARS.find((sel) => document.querySelector(sel)) ?? null
          const toolbar = toolbarSelector ? (document.querySelector(toolbarSelector) as HTMLElement) : null
          return {
            rows: rows.length,
            firstRowTop: first ? Math.round(first.getBoundingClientRect().top) : null,
            firstRowHeight: firstHeight,
            tallestRowHeight: heights.length ? Math.max(...heights) : null,
            rowsTallerThanFirst: firstHeight === null ? 0 : heights.filter((h) => h > firstHeight).length,
            toolbarHeight: toolbar ? Math.round(toolbar.getBoundingClientRect().height) : null,
            toolbarSelector,
            scrollWidth: doc.scrollWidth,
            clientWidth: doc.clientWidth,
            scrollHeight: doc.scrollHeight,
          }
        })
        console.log(`[audit] ${screen.slug} ${vp.name} rows=${m.rows} firstRowTop=${m.firstRowTop} firstRowHeight=${m.firstRowHeight} tallestRowHeight=${m.tallestRowHeight} rowsTallerThanFirst=${m.rowsTallerThanFirst} toolbarHeight=${m.toolbarHeight} toolbarSelector=${m.toolbarSelector} scrollW=${m.scrollWidth} clientW=${m.clientWidth} scrollH=${m.scrollHeight}`)
      }
    }
    expect(problems, 'no script error and no failing request on the three screens').toEqual([])
  } finally { await ctx.close() }
})
