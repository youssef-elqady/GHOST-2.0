import { expect, test } from '@playwright/test'
import { mkdirSync } from 'node:fs'
import { adminPage, API, pageReady, pw, staffPage } from './support/helpers'
import { seedAuditData } from './support/audit-seed'

// The owner's frontend audit (11 Dec 2026): every screen in the admin app, photographed at 1920x1080 and 1280x720,
// viewport and full page, with real rows from a real API and a real database.
//
// The route list is taken from the router itself (frontend/app/admin/**/page.tsx) and the names from the sidebar's own
// label table (components/admin-shell.tsx): twenty-six screens in the shell plus seven detail routes that only appear
// when a record is open. /admin/login is left out on purpose, it is the sign-in form, not a screen of the system.
//
// Everything here is measurement. It writes into e2e/screenshots (the folder the workflow uploads and the only one that
// survives both passes) and prints, per screen, the row count, the first row's height, the tallest row, how many rows
// are taller than the first, the toolbar it found, and the scroll figures. A screen with no rows is listed at the end
// instead of being quietly photographed as an empty page.
// One image per screen, viewport only, at the size the shop's screen actually runs: the owner does not want a
// multi-width set, he wants the screen as it looks when he opens it (12 Dec 2026). No full-page captures either.
const VIEWPORT = { width: 1920, height: 1080 }

type Screen = { route: string; slug: string; idFrom?: 'sale' | 'session' | 'shift' | 'device' | 'supplier' | 'debt' | 'employee' }

const SCREENS: Screen[] = [
  // The staff POS screen, at '/', is not under /admin and it is not an admin screen: it needs the staff session, so it
  // is captured with staffPage below rather than in the admin loop (owner, 12 Dec 2026).
  { route: '/', slug: 'pos' },
  { route: '/admin', slug: 'overview' },
  { route: '/admin/analytics', slug: 'analytics' },
  { route: '/admin/sessions', slug: 'sessions' },
  { route: '/admin/devices', slug: 'devices' },
  { route: '/admin/products', slug: 'products' },
  { route: '/admin/inventory', slug: 'inventory' },
  { route: '/admin/catalog', slug: 'catalog' },
  { route: '/admin/ingredients', slug: 'ingredients' },
  { route: '/admin/suppliers', slug: 'suppliers' },
  { route: '/admin/sales', slug: 'sales' },
  { route: '/admin/debts', slug: 'debts' },
  { route: '/admin/special-prices', slug: 'special-prices' },
  { route: '/admin/workers', slug: 'workers' },
  { route: '/admin/employees', slug: 'employees' },
  { route: '/admin/shifts', slug: 'shifts' },
  { route: '/admin/cash-reconciliation', slug: 'cash-reconciliation' },
  { route: '/admin/collections', slug: 'collections' },
  { route: '/admin/attendance', slug: 'attendance' },
  { route: '/admin/tasks', slug: 'tasks' },
  { route: '/admin/profit', slug: 'profit' },
  { route: '/admin/expenses', slug: 'expenses' },
  { route: '/admin/payables', slug: 'payables' },
  { route: '/admin/reports', slug: 'reports' },
  { route: '/admin/audit-logs', slug: 'audit-logs' },
  { route: '/admin/users-roles', slug: 'users-roles' },
  { route: '/admin/settings', slug: 'settings' },
  // The seven detail routes, opened on a real record taken from the list endpoint. A route with nothing to open is
  // skipped and named at the end rather than pointed at an invented id.
  { route: '/admin/sales/{id}', slug: 'sale-detail', idFrom: 'sale' },
  { route: '/admin/sessions/{id}', slug: 'session-detail', idFrom: 'session' },
  { route: '/admin/shifts/{id}', slug: 'shift-detail', idFrom: 'shift' },
  { route: '/admin/devices/{id}', slug: 'device-detail', idFrom: 'device' },
  { route: '/admin/suppliers/{id}', slug: 'supplier-detail', idFrom: 'supplier' },
  { route: '/admin/debts/{id}', slug: 'debt-detail', idFrom: 'debt' },
  { route: '/admin/employees/{id}', slug: 'employee-detail', idFrom: 'employee' },
]

const ROW_SELECTOR = '.calm-device-row, .admin-data-table tbody tr, .admin-list-row, .admin-card-row'
const TOOLBARS = ['.section-tabs', '[role="tablist"]', '.admin-table-tools', '.admin-tabs', '.admin-filter-bar']

test('audit captures: every admin screen at two widths', async ({ browser, request }) => {
  test.setTimeout(900_000)
  await seedAuditData(request)

  const login = await request.post(`${API}/api/auth/login`, { data: { username: 'e2e_admin', password: pw }, headers: { 'X-GHOST-Request': '1' } })
  expect(login.status(), 'admin login for the id lookups').toBeLessThan(300)
  const admin = { Authorization: `Bearer ${(await login.json()).accessToken as string}`, 'X-GHOST-Request': '1' }

  // A real record per detail route, read from the endpoint the list screen itself reads.
  const firstOf = async (path: string, pick: (row: Record<string, unknown>) => string | null): Promise<string | null> => {
    try {
      const body = await (await request.get(`${API}${path}`, { headers: admin })).json()
      const rows = Array.isArray(body) ? body : (body?.items ?? [])
      for (const row of rows) {
        const id = pick(row)
        if (id) return id
      }
    } catch { /* a screen with nothing to open is reported, not guessed at */ }
    return null
  }
  const ids: Record<string, string | null> = {
    sale: await firstOf('/api/sales?pageSize=5', (r) => (r.id as string) ?? null),
    session: await firstOf('/api/sessions?pageSize=5', (r) => (r.id as string) ?? null),
    shift: await firstOf('/api/shifts?pageSize=5', (r) => (r.id as string) ?? null),
    device: await firstOf('/api/devices', (r) => (r.id as string) ?? null),
    // The supplier detail route takes the supplier's name, not an id: admin-section-view maps the slug back to a name.
    supplier: 'شركة البيبسي',
    debt: await firstOf('/api/debts?pageSize=5', (r) => ((r.saleId ?? r.id) as string) ?? null),
    employee: await firstOf('/api/employees?pageSize=5', (r) => ((r.id ?? r.recordId) as string) ?? null),
  }

  const { ctx, page } = await adminPage(browser)
  const problems: string[] = []
  const empty: string[] = []
  const skipped: string[] = []
  page.on('pageerror', (e) => problems.push(`script: ${e.message}`))
  page.on('response', (r) => { if (r.status() >= 500 && r.url().includes('/api/')) problems.push(`${r.status()} ${new URL(r.url()).pathname}`) })
  mkdirSync('screenshots', { recursive: true })

  // The POS first, in its own staff session: an admin cookie on '/' lands on /admin, so the admin context would have
  // photographed the overview twice and called the second one POS.
  {
    const staff = await staffPage(browser)
    try {
      await staff.page.setViewportSize(VIEWPORT)
      await staff.page.goto('/')
      await pageReady(staff.page)
      await staff.page.screenshot({ path: 'screenshots/audit-pos.png' })
      const rows = await staff.page.evaluate(() => document.querySelectorAll('.calm-device-row, .pos-tile, .admin-data-table tbody tr').length)
      console.log(`[audit] pos rows=${rows}`)
      if (rows === 0) empty.push('pos')
    } finally { await staff.ctx.close() }
  }
  try {
    for (const screen of SCREENS) {
      if (screen.slug === 'pos') continue // captured above with the staff session
      let route = screen.route
      if (screen.idFrom) {
        const id = ids[screen.idFrom]
        if (!id) { skipped.push(`${screen.slug} (nothing to open)`); continue }
        route = route.replace('{id}', encodeURIComponent(id))
      }
      {
        await page.setViewportSize(VIEWPORT)
        await page.goto(route)
        await pageReady(page)
        await page.screenshot({ path: `screenshots/audit-${screen.slug}.png` })
        const m = await page.evaluate(({ rowSelector, toolbars }) => {
          const doc = document.documentElement
          const rows = Array.from(document.querySelectorAll(rowSelector)) as HTMLElement[]
          const first = rows[0]
          // Every row, not just the first: a row that carries a second badge wraps its button onto a second line and is
          // taller, and measuring only row one reported a calm 78 on a screen that had wrapped rows further down.
          const heights = rows.map((r) => Math.round(r.getBoundingClientRect().height))
          const firstHeight = first ? Math.round(first.getBoundingClientRect().height) : null
          const toolbarSelector = toolbars.find((sel) => document.querySelector(sel)) ?? null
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
        }, { rowSelector: ROW_SELECTOR, toolbars: TOOLBARS })
        if (m.rows === 0) empty.push(screen.slug)
        console.log(`[audit] ${screen.slug} rows=${m.rows} firstRowTop=${m.firstRowTop} firstRowHeight=${m.firstRowHeight} tallestRowHeight=${m.tallestRowHeight} rowsTallerThanFirst=${m.rowsTallerThanFirst} toolbarHeight=${m.toolbarHeight} toolbarSelector=${m.toolbarSelector} scrollW=${m.scrollWidth} clientW=${m.clientWidth} scrollH=${m.scrollHeight}`)
      }
    }
    console.log(`[audit-summary] screens=${SCREENS.length} captured=${SCREENS.length - skipped.length} empty=${empty.length} skipped=${skipped.length}`)
    if (empty.length) console.log(`[audit-empty] ${empty.join(', ')}`)
    if (skipped.length) console.log(`[audit-skipped] ${skipped.join(', ')}`)
    expect(problems, 'no script error and no failing request on any screen').toEqual([])
  } finally { await ctx.close() }
})
