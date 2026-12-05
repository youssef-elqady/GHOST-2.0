import { test } from '@playwright/test'
import { mkdirSync } from 'node:fs'
import { SETUPS } from './setups'

// The four viewports the owner approved, in the order they are captured. 1536x864 is the one his 1920x1080 screen
// at 125% scaling actually renders, so it is never skipped.
const VIEWPORTS = [
  { name: '1920x1080', width: 1920, height: 1080 },
  { name: '1536x864', width: 1536, height: 864 },
  { name: '1440x813', width: 1440, height: 813 },
  { name: '1366x768', width: 1366, height: 768 },
  { name: '1280x720', width: 1280, height: 720 },
]

const ROUTE = process.env.CAPTURE_ROUTE ?? ''
const LABEL = process.env.CAPTURE_LABEL ?? 'before'
const OUT = process.env.CAPTURE_OUT ?? 'ui-capture'

test(`capture ${ROUTE} (${LABEL})`, async ({ browser }) => {
  const setup = SETUPS[ROUTE]
  if (!setup) throw new Error(`no deterministic seed registered for route ${ROUTE} in ui-capture/setups.ts`)
  mkdirSync(OUT, { recursive: true })

  // One viewport per job when CAPTURE_VIEWPORT is set: every job has its own fresh database, so the seed runs exactly once
  // and every image comes from the same data (a seed run per viewport would pile rows up in one database).
  const only = process.env.CAPTURE_VIEWPORT
  for (const vp of VIEWPORTS.filter((v) => !only || v.name === only)) {
    const context = await browser.newContext({ viewport: { width: vp.width, height: vp.height }, deviceScaleFactor: 1 })
    const page = await context.newPage()
    const problems: string[] = []
    page.on('pageerror', (e) => problems.push(`pageerror: ${e.message}`))
    page.on('console', (m) => { if (m.type() === 'error') problems.push(`console: ${m.text()}`) })
    page.on('response', (r) => {
      if (r.url().includes('/api/') && r.status() >= 400 && r.status() !== 401) problems.push(`${r.status()} ${new URL(r.url()).pathname}`)
    })

    await setup(page)
    await page.goto(ROUTE)
    await page.waitForLoadState('networkidle')
    await page.waitForTimeout(700) // the shell settles its own layout after data lands

    const slug = ROUTE === '/' ? 'staff-root' : ROUTE.replace(/^\//, '').replace(/\//g, '-')
    const file = `${OUT}/${LABEL}-${slug}-${vp.name}.png`
    await page.screenshot({ path: file, fullPage: false })
    const full = `${OUT}/${LABEL}-${slug}-full-${vp.name}.png`
    await page.screenshot({ path: full, fullPage: true })

    // The four assertions, printed rather than asserted: a capture run reports, the page's own spec asserts.
    const m = await page.evaluate(() => {
      const doc = document.documentElement
      const overflowing = [...document.querySelectorAll<HTMLElement>('body *')].filter(
        (el) => el.getBoundingClientRect().right > doc.clientWidth + 1,
      ).length
      return {
        scrollW: doc.scrollWidth,
        clientW: doc.clientWidth,
        scrollH: doc.scrollHeight,
        overflowing,
      }
    })
    console.log(`[capture] ${vp.name} ${ROUTE} scrollW=${m.scrollW} clientW=${m.clientW} scrollH=${m.scrollH} overflowing=${m.overflowing} problems=${problems.length}`)
    if (problems.length) console.log(`[capture] problems: ${problems.slice(0, 8).join(' | ')}`)
    await context.close()
  }
})
