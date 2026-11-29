import AxeBuilder from '@axe-core/playwright'
import { expect, test } from '@playwright/test'
import * as fs from 'node:fs'
import { adminPage, adminRoutes, API, settle } from './support/helpers'

// Accessibility (critical violations fail; the rest is written to test-results/a11y.json), print layout, and measured speed.
test('a11y: no critical violations on admin screens', async ({ browser }) => {
  test.setTimeout(240_000)
  const { page } = await adminPage(browser)
  const report: Record<string, { id: string; impact: string | null | undefined; nodes: number }[]> = {}
  const critical: string[] = []
  for (const r of ['', '/devices', '/products', '/inventory', '/sales', '/reports', '/shifts']) {
    await page.goto('/admin' + r); await settle(page)
    const res = await new AxeBuilder({ page }).analyze()
    report['/admin' + r] = res.violations.map((v) => ({ id: v.id, impact: v.impact, nodes: v.nodes.length }))
    for (const v of res.violations) {
      if (v.id !== 'color-contrast' && v.id !== 'heading-order') continue
      for (const n of v.nodes.slice(0, 12)) {
        const d = (n.any[0]?.data ?? {}) as { fgColor?: string; bgColor?: string; contrastRatio?: number; expectedContrastRatio?: string }
        console.log(`AXE ${v.id} /admin${r} target=${JSON.stringify(n.target)} fg=${d.fgColor ?? ''} bg=${d.bgColor ?? ''} ratio=${d.contrastRatio ?? ''} need=${d.expectedContrastRatio ?? ''} msg=${(n.any[0]?.message ?? '').slice(0, 90)}`)
      }
    }
    for (const v of res.violations) if (v.impact === 'critical') critical.push(`/admin${r}: ${v.id} (${v.nodes.length})`)
  }
  fs.mkdirSync('test-results', { recursive: true })
  fs.writeFileSync('test-results/a11y.json', JSON.stringify(report, null, 2))
  console.log('a11y violations per page', JSON.stringify(Object.fromEntries(Object.entries(report).map(([k, v]) => [k, v.map((x) => `${x.id}:${x.impact}`)]))))
  expect(critical).toEqual([])
})

test('print: reports and sales fit the page and export to PDF', async ({ browser }) => {
  test.setTimeout(120_000)
  const { page } = await adminPage(browser)
  const problems: string[] = []
  for (const r of ['/reports', '/sales']) {
    await page.goto('/admin' + r); await settle(page)
    await page.emulateMedia({ media: 'print' })
    const over = await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth)
    if (over > 4) problems.push(`${r}: print overflow ${over}px`)
    const pdf = await page.pdf({ format: 'A4' })
    fs.writeFileSync(`test-results/print-${r.slice(1)}.pdf`, pdf)
    // Core added an A4 RTL print stylesheet for pages: a printed report must not be blank.
    console.log(`print ${r}: pdf ${pdf.length} bytes`)
    if (pdf.length < 6000) problems.push(`${r}: printed page looks blank (${pdf.length} bytes)`)
    await page.screenshot({ path: `test-results/print-${r.slice(1)}.png`, fullPage: true })
    await page.emulateMedia({ media: 'screen' })
  }
  expect(problems).toEqual([])
})

// Speed on real flows with the small CI data set: page load and every API call are measured and written to test-results/perf.json.
test('perf: page loads and API calls stay fast', async ({ browser }) => {
  test.setTimeout(180_000)
  const { page } = await adminPage(browser)
  const calls: { path: string; ms: number; status: number }[] = []
  page.on('requestfinished', async (req) => {
    if (!req.url().startsWith(API)) return
    const t = req.timing(); const res = await req.response()
    calls.push({ path: `${req.method()} ${new URL(req.url()).pathname}`, ms: Math.round(t.responseEnd - t.requestStart), status: res?.status() ?? 0 })
  })
  const pages: { route: string; loadMs: number; settledMs: number; apiCalls: number }[] = []
  for (const r of adminRoutes) {
    const before = calls.length
    const t0 = Date.now()
    await page.goto('/admin' + r)
    const loadMs = await page.evaluate(() => Math.round((performance.getEntriesByType('navigation')[0] as PerformanceNavigationTiming).loadEventEnd))
    await settle(page)
    pages.push({ route: '/admin' + r, loadMs, settledMs: Date.now() - t0, apiCalls: calls.length - before })
  }
  fs.writeFileSync('test-results/perf.json', JSON.stringify({ pages, slowestApi: [...calls].sort((a, b) => b.ms - a.ms).slice(0, 10) }, null, 2))
  console.table(pages)
  console.log('slowest API calls', JSON.stringify([...calls].sort((a, b) => b.ms - a.ms).slice(0, 5)))
  const slowPages = pages.filter((p) => p.loadMs > 3000).map((p) => `${p.route} load ${p.loadMs}ms`)
  const chatty = pages.filter((p) => p.apiCalls > 25).map((p) => `${p.route} made ${p.apiCalls} API calls`)
  const slowApi = calls.filter((c) => c.ms > 1500).map((c) => `${c.path} ${c.ms}ms`)
  expect([...slowPages, ...chatty, ...slowApi]).toEqual([])
})

// Which request is still open when /admin/sales is "not idle"? Logs every request with start/end and the ones unfinished at 3 s.
test('trace: requests on /admin/sales', async ({ browser }) => {
  test.setTimeout(60_000)
  const { page } = await adminPage(browser)
  const t0 = Date.now()
  const open = new Map<string, number>()
  const done: string[] = []
  page.on('request', (r) => { if (!/_next\/static|\.(png|svg|woff2?|ico)$/.test(r.url())) open.set(r.url() + '#' + r.method() + '#' + Date.now(), Date.now() - t0) })
  page.on('requestfinished', (r) => { for (const k of open.keys()) if (k.startsWith(r.url() + '#' + r.method())) { done.push(`${r.method()} ${new URL(r.url()).pathname} start=${open.get(k)}ms end=${Date.now() - t0}ms`); open.delete(k); break } })
  await page.goto('/admin/sales')
  await page.waitForTimeout(3500)
  console.log('SALES TRACE finished:\n' + done.join('\n'))
  console.log('SALES TRACE still open at 3.5s:\n' + [...open.entries()].map(([k, v]) => `${k.split('#')[1]} ${new URL(k.split('#')[0]).pathname} started ${v}ms`).join('\n'))
  const r = await page.evaluate(() => performance.getEntriesByType('resource').filter((e) => e.duration > 500).map((e) => `${e.name} ${Math.round(e.duration)}ms`))
  console.log('SALES TRACE resources over 500ms: ' + JSON.stringify(r))
})

// Overview (/admin): every API call with start, end, duration, status, so server time and browser time can be told apart.
test('trace: API calls on /admin overview', async ({ browser }) => {
  test.setTimeout(60_000)
  const { page } = await adminPage(browser)
  const t0 = Date.now()
  const rows: string[] = []
  const starts = new Map<unknown, number>()
  page.on('request', (r) => { if (r.url().includes('/api/')) starts.set(r, Date.now() - t0) })
  page.on('requestfinished', async (r) => {
    if (!starts.has(r)) return
    const resp = await r.response()
    const t = r.timing()
    rows.push(`${r.method()} ${new URL(r.url()).pathname}${new URL(r.url()).search} status=${resp?.status()} start=${starts.get(r)}ms end=${Date.now() - t0}ms wait(server)=${Math.round(t.responseStart - t.requestStart)}ms download=${Math.round(t.responseEnd - t.responseStart)}ms`)
    starts.delete(r)
  })
  await page.goto('/admin')
  await page.waitForTimeout(6000)
  const nav = await page.evaluate(() => { const n = performance.getEntriesByType('navigation')[0] as PerformanceNavigationTiming; const lcp = performance.getEntriesByType('largest-contentful-paint').pop() as PerformanceEntry | undefined; return { domContentLoaded: Math.round(n.domContentLoadedEventEnd), load: Math.round(n.loadEventEnd), lcp: lcp ? Math.round(lcp.startTime) : null } })
  console.log('OVERVIEW TRACE navigation ' + JSON.stringify(nav))
  console.log('OVERVIEW TRACE API calls:\n' + rows.join('\n'))
  console.log('OVERVIEW TRACE still open at 6s: ' + JSON.stringify([...starts.entries()].map(([k, v]) => `${(k as { url(): string }).url()} started ${v}ms`)))
})
