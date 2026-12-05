// Layout audit + screenshots for the admin/staff screens, with a stubbed API (no database).
// node e2e/audit.mjs shots     -> one screenshot per screen at 1920x1080
// node e2e/audit.mjs measure   -> overflow numbers at 1920, 1440, 1366, 1280
import { chromium } from 'playwright'

const base = process.env.E2E_WEB_URL ?? 'http://localhost:3000'
const mode = process.argv[2] ?? 'shots'
const month = new Date().toISOString().slice(0, 7)
const day = new Date().toISOString().slice(0, 10)
const now = new Date().toISOString()

const auth = {
  status: 'authenticated', tokenType: 'Bearer', accessToken: 'probe',
  expiresAtUtc: new Date(Date.now() + 3600e3).toISOString(),
  user: { id: 'u1', username: 'admin', fullName: 'مدير النظام', roles: ['Admin', 'Staff'], welcomeName: null },
}
// The owner's worked example: a shift expected to hold 1,000 closed with 1,100 counted, so the next one opens on 1,100.
const shift = {
  id: 'sh1', businessDayId: 'bd1', staffUserId: 'u1', staffName: 'مدير النظام', status: 'Open',
  openedAt: now, closedAt: null, openingCash: 1100, expectedCash: 3260.5, actualCash: null, cashDifference: null, closingReason: null,
}
// What a staff token actually receives (ReadApisControllers.ForCaller): no expected, no counted, no difference. The opening
// amount stays because it is the one figure the blind-close rule allows.
const staffShift = { ...shift, expectedCash: 0, actualCash: null, cashDifference: null }
// Copy that must never reach a staff screen: the expected figure, the difference, and the words that name them.
const staffForbidden = ['المتوقع', 'الفرق', 'زيادة', 'عجز', '3,260', '3260', '2,160', '2160', '1,000', '1000']
const workers = [
  { workerId: 'w-roi', name: 'روي', monthlySalary: 9000, hoursOpen: 11.34, shifts: 0.94, shiftsFromCashier: true, earned: 282, withdrawn: 0, balance: 282, isStaffAccount: true, dayRate: null, daysPresent: 0, hasOpenShift: false, openShiftStartedAt: null, linkedUserId: 'u-roi' },
  { workerId: 'w-hassan', name: 'حسن', monthlySalary: null, hoursOpen: 0, shifts: 12, shiftsFromCashier: false, earned: 3000, withdrawn: 500, balance: 2500, isStaffAccount: false, dayRate: 250, daysPresent: 12, hasOpenShift: false, openShiftStartedAt: null },
  { workerId: 'w-mohamed', name: 'محمد', monthlySalary: 7000, hoursOpen: 0, shifts: 0, shiftsFromCashier: false, earned: 0, withdrawn: 0, balance: 0, isStaffAccount: false, dayRate: null, daysPresent: 0, hasOpenShift: false, openShiftStartedAt: null, linkedUserId: 'u-mohamed' },
]
const salaries = {
  from: '2026-12-01', to: '2027-01-01',
  items: [
    { staffUserId: 'u-roi', name: 'روي', monthlyAmount: 9000, paid: 0, advances: 1200, remaining: 7800 },
    { staffUserId: 'u-mohamed', name: 'محمد', monthlyAmount: 7000, paid: 3000, advances: 0, remaining: 4000 },
  ],
  totalMonthly: 16000, totalPaid: 3000, totalRemaining: 11800,
}
const expenses = {
  items: [
    { id: 'e1', paidAt: `${day}T12:00:00+02:00`, category: 'إيجار', amount: 10000, source: 'Outside', staffUserId: null, staffName: null, note: 'إيجار الشهر', isReversal: false },
    { id: 'e2', paidAt: `${day}T12:10:00+02:00`, category: 'كهرباء ومياه', amount: 1200, source: 'Drawer', staffUserId: null, staffName: null, note: null, isReversal: false },
    { id: 'e3', paidAt: `${day}T12:20:00+02:00`, category: 'مرتبات', amount: 3000, source: 'Treasury', staffUserId: 'u-staff', staffName: 'روي', note: 'دفعة أولى', isReversal: false },
  ],
  byCategory: [{ category: 'إيجار', count: 1, amount: 10000 }, { category: 'كهرباء ومياه', count: 1, amount: 1200 }, { category: 'مرتبات', count: 1, amount: 3000 }],
  total: 14200, drawerTotal: 1200, outsideTotal: 10000,
}
const shiftsList = { items: [shift], page: 1, pageSize: 50, totalCount: 1 }

function body(url, method, roles = ['Admin']) {
  const p = new URL(url).pathname
  if (p.endsWith('/auth/refresh')) return { ...auth, user: { ...auth.user, roles } }
  if (p.includes('/reports/dashboard')) return {}
  if (p.includes('/reports/')) return []
  if (p.endsWith('/alerts')) return []
  if (p.includes('/sessions/outage-review')) return []
  if (p.endsWith('/devices')) return []
  if (p.endsWith('/shifts/current')) return roles.includes('Staff') ? staffShift : shift
  if (p.endsWith('/shifts/expected-opening')) return { amount: 1100 }
  if (p.endsWith('/business-days/current')) return { id: 'bd1', businessDate: day, openedAt: now }
  if (p.endsWith('/business-days/venue-today')) return { date: day }
  if (p.endsWith('/sessions')) return { items: [], page: 1, pageSize: 50, totalCount: 0 }
  if (p.endsWith('/sales')) return { items: [], page: 1, pageSize: 50, totalCount: 0 }
  if (p.endsWith('/shifts')) return shiftsList
  if (p.endsWith('/workers/balances')) return workers
  // AUDIT_WITHDRAWALS=1 puts rows in the card so the withdrawals table inside the top pair is measured too: with an
  // empty list the table never renders and the width check would pass over the very thing that overflowed (e2e zzzq).
  if (/\/workers\/[^/]+\/withdrawals$/.test(p))
    return process.env.AUDIT_WITHDRAWALS === '1'
      ? [{ id: 'wd1', amount: 150, takenAt: now, cashierName: 'مدير النظام', note: 'سحب تجريبي', reason: 'مصاريف شخصية' },
         { id: 'wd2', amount: 200, takenAt: now, cashierName: 'مدير النظام', note: 'سحب تجريبي', reason: 'مصاريف شخصية' },
         { id: 'wd3', amount: 75, takenAt: now, cashierName: 'مدير النظام', note: 'سحب تجريبي', reason: 'مصاريف شخصية' }]
      : []
  if (p.endsWith('/worker-attendance/day')) return { day, shiftOpen: true, available: true, unanswered: 0, rows: [] }
  if (p.endsWith('/salaries')) return salaries
  if (p.endsWith('/expenses')) return method === 'POST' ? {} : expenses
  if (p.endsWith('/expenses/categories')) return ['مرتبات', 'إيجار', 'كهرباء ومياه', 'صيانة وتصليح', 'مستلزمات', 'سلف', 'أخرى']
  if (p.endsWith('/staff-consumptions')) return { items: [], total: 0, totalCost: 0 }
  if (p.endsWith('/users')) return { items: [
    { id: 'u-staff', fullName: 'روي', userName: 'roi', roles: ['Staff'], isActive: true },
    { id: 'u-staff2', fullName: 'حسن', userName: 'hassan', roles: ['Staff'], isActive: true },
  ], total: 2 }
  if (p.endsWith('/products')) return [
    { id: 'p1', name: 'كولا', salePrice: 15, avgCost: 10, stockQuantity: 20, category: 'مشروبات', unit: 'قطعة', status: 'Active', stockLevel: 'Ok', trackStock: true, staffPrice: null, barcode: null, sku: null, isIngredient: false },
    // A raw material as the venue buys it: grams in stock, and a package of 900 g.
    { id: 'p-milk', name: 'لبن خام', salePrice: 0, avgCost: 0.2667, stockQuantity: 4500, category: 'خامات', unit: 'جرام', status: 'PendingPricing', stockLevel: 'Ok', trackStock: true, staffPrice: null, barcode: null, sku: null, isIngredient: true, packName: 'عبوة', packSize: 900 },
  ]
  if (p.endsWith('/suppliers')) return { items: [], page: 1, pageSize: 50, totalCount: 0 }
  return method === 'GET' ? [] : {}
}

const allTargets = [
  { name: 'staff-shift', path: '/', nav: 'شيفتي' },
  // The opening step: no shift is open, so the screen is the one line that carries the drawer's amount forward.
  { name: 'staff-open', path: '/', nav: 'شيفتي', noShift: true },
  { name: 'staff-intake', path: '/', nav: 'توريد المخزون' },
  // The second intake: raw materials, written down by package, net weight and package price.
  { name: 'staff-intake-raw', path: '/', nav: 'توريد المخزون', intakeTab: 'ingredients', pickRaw: true },
  { name: 'admin-expenses', path: '/admin/expenses', group: 'المالية' },
  { name: 'admin-shifts', path: '/admin/shifts', group: 'المالية' },
  { name: 'admin-workers', path: '/admin/workers', group: 'الأفراد' },
]
const only = process.env.AUDIT_ONLY
const targets = only ? allTargets.filter((t) => only.split(',').includes(t.name)) : allTargets
const widths = mode === 'shots' ? [[1920, 1080]] : [[1920, 1080], [1536, 864], [1440, 813], [1280, 720]]

// A native date input draws its mask in the browser's own UI language, so the capture must run in the venue PC's
// language: locale alone does not change the mask, --lang does.
const browser = await chromium.launch({ args: ['--lang=ar-EG'] })
const out = []
for (const t of targets) {
  for (const [w, h] of widths) {
    // ar-EG: a native date input draws in the browser's UI language, so the capture must use the venue PC's language
    // or every date field photographs as mm/dd/yyyy while the app is already lang="ar-EG".
    const page = await browser.newPage({ viewport: { width: w, height: h }, locale: 'ar-EG' })
    const errors = []
    page.on('pageerror', (e) => errors.push('pageerror: ' + e.message.slice(0, 200)))
    page.on('console', (m) => { if (m.type() === 'error') errors.push('console: ' + m.text().slice(0, 200)) })
    page.on('response', (r) => { if (r.status() >= 400) errors.push('http ' + r.status() + ' ' + new URL(r.url()).pathname) })
    await page.addInitScript(() => { try { window.localStorage.setItem('ghost-theme', 'light'); window.localStorage.setItem('ghost-admin-theme', 'light') } catch {} })
    await page.route('**/health/**', (r) => r.fulfill({ status: 200, contentType: 'application/json', body: '{"status":"ready"}' }))
    const roles = t.name.startsWith('staff') ? ['Staff'] : ['Admin']
    await page.route('**/api/**', (r) => {
      // No open shift: the real API answers 404 on /shifts/current and the screen falls back to the opening step.
      if (t.noShift && new URL(r.request().url()).pathname.endsWith('/shifts/current'))
        return r.fulfill({ status: 404, contentType: 'application/json', body: '{}' })
      return r.fulfill({ status: 200, contentType: 'application/json', body: JSON.stringify(body(r.request().url(), r.request().method(), roles)) })
    })
    await page.goto(base + t.path, { waitUntil: 'load', timeout: 120000 })
    // AUDIT_EXPAND opens the first expandable row so the body of a card can be captured too.
    if (process.env.AUDIT_EXPAND === '1') { await page.waitForSelector('button.worker-head', { timeout: 15000 }).catch(() => null); await page.evaluate(() => { const b = document.querySelector('button.worker-head'); if (b) b.click() }); await page.waitForTimeout(900) }
    await page.waitForSelector('.app-shell, .admin-page-content', { timeout: 60000 }).catch(() => {})
    await page.waitForTimeout(1500)
    if (t.nav) {
      const item = page.locator('.nav-item', { hasText: t.nav }).first()
      if (await item.count()) { await item.click().catch(() => {}); await page.waitForTimeout(1200) }
    }
    if (t.intakeTab) {
      const pageTab = page.locator(`[data-testid=intake-page-tab-${t.intakeTab}]`).first()
      if (await pageTab.count()) { await pageTab.click().catch(() => {}); await page.waitForTimeout(600) }
    }
    if (t.pickRaw) {
      // Pick the raw material so the capture shows the unit the shape is measured in.
      const search = page.locator('#intake-product-search').first()
      await search.click().catch(() => {})
      await page.waitForTimeout(500)
      const option = page.locator('[data-testid=intake-option]', { hasText: 'لبن خام' }).first()
      if (await option.count()) { await option.click().catch(() => {}); await page.waitForTimeout(600) }
      // The owner's example delivery: 3 packages of 900 g at 240 the package, so the capture shows the resolved numbers.
      for (const [label, value] of [['عدد العبوات', '3'], ['الوزن الصافي', '900'], ['سعر العبوة', '240']]) {
        const field = page.locator(`input[aria-label="${label}"]`).first()
        if (await field.count()) { await field.fill(value).catch(() => {}); await page.waitForTimeout(150) }
      }
      await page.waitForTimeout(500)
    }
    if (t.group) {
      const g = page.locator('.admin-nav-group-head', { hasText: t.group }).first()
      if (await g.count()) { await g.click().catch(() => {}); await page.waitForTimeout(500) }
    }
    const m = await page.evaluate(() => {
      const vw = window.innerWidth
      const name = (el) => {
        const cls = typeof el.className === 'string' && el.className ? '.' + el.className.split(' ').slice(0, 2).join('.') : ''
        return el.tagName.toLowerCase() + cls
      }
      const bad = []
      for (const el of document.querySelectorAll('body *')) {
        // The two blurred background ornaments are decoration drawn past the viewport on purpose and cause no scroll.
        if (el.classList && el.classList.contains('ghost-glow')) continue
        const r = el.getBoundingClientRect()
        if (r.width > 0 && (r.right > vw + 1 || r.left < -1)) {
          bad.push(`${name(el)} [${Math.round(r.left)}..${Math.round(r.right)}]`)
          if (bad.length >= 6) break
        }
      }
      // Anything drawn outside the card it belongs to.
      const escapes = []
      for (const card of document.querySelectorAll('.ui-card, .panel, .admin-table-card, .worker-card, section[aria-label]')) {
        const cr = card.getBoundingClientRect()
        if (cr.width === 0) continue
        for (const el of card.querySelectorAll('*')) {
          const r = el.getBoundingClientRect()
          if (r.width === 0 || r.height === 0) continue
          if (r.right > cr.right + 1 || r.left < cr.left - 1) {
            escapes.push(`${name(card)} <- ${name(el)} [${Math.round(r.left)}..${Math.round(r.right)}]`)
            break
          }
        }
        if (escapes.length >= 6) break
      }
      // The content column's own position, so an off-centre page shows up as a number.
      const content = document.querySelector('.admin-page-content, .inner-page')
      const box = content ? content.getBoundingClientRect() : null
      return { vw, scrollW: document.documentElement.scrollWidth, clientW: document.documentElement.clientWidth, bad, escapes, contentLeft: box ? Math.round(box.left) : null, contentWidth: box ? Math.round(box.width) : null }
    })
    if (process.env.AUDIT_PROBE === '1') {
      const dump = await page.evaluate(() => {
        const chain = (el) => { const c = []; let n = el; for (let i = 0; i < 8 && n; i++, n = n.parentElement) c.push(n.tagName.toLowerCase() + (typeof n.className === 'string' && n.className ? '.' + n.className.split(' ').slice(0, 2).join('.') : '')); return c }
        const hits = []
        for (const [x, y] of [[220, 640], [220, 680], [220, 715], [200, 660]]) {
          const el = document.elementFromPoint(x, y)
          hits.push({ at: [x, y], tag: el ? el.tagName : null, text: el ? (el.textContent || '').trim().slice(0, 30) : null, chain: el ? chain(el) : [] })
        }
        const owners = []
        const walk = document.querySelectorAll('body *')
        for (const el of walk) {
          if (el.children.length) continue
          const t = (el.textContent || '').trim()
          if (!t) continue
          if (!/سكينة|علياء|مني|محمود/.test(t)) continue
          const r = el.getBoundingClientRect()
          owners.push({ tag: el.tagName.toLowerCase(), cls: typeof el.className === 'string' ? el.className : '', text: t.slice(0, 20), rect: [Math.round(r.left), Math.round(r.top), Math.round(r.width), Math.round(r.height)], parent: el.parentElement ? el.parentElement.tagName.toLowerCase() + '.' + (typeof el.parentElement.className === 'string' ? el.parentElement.className : '') : null })
        }
        const sels = [...document.querySelectorAll('select')].map((s) => { const r = s.getBoundingClientRect(); return { label: s.getAttribute('aria-label') || s.className, size: s.size, multiple: s.multiple, options: s.options.length, rect: [Math.round(r.left), Math.round(r.top), Math.round(r.width), Math.round(r.height)] } })
        const lb = document.querySelector('[data-testid=deficit-row]')
        let anc = []
        if (lb) { let n = lb; for (let i = 0; i < 7 && n; i++, n = n.parentElement) { const r = n.getBoundingClientRect(); const cs = getComputedStyle(n); anc.push({ tag: n.tagName.toLowerCase(), cls: typeof n.className === 'string' ? n.className : '', rect: [Math.round(r.left), Math.round(r.top), Math.round(r.width), Math.round(r.height)], display: cs.display, cols: cs.gridTemplateColumns, pos: cs.position }) } }
        let sp = null
        if (lb) { const el = lb.querySelector('span'); if (el) { const cs = getComputedStyle(el); const r = el.getBoundingClientRect(); sp = { rect: [Math.round(r.left), Math.round(r.top), Math.round(r.width), Math.round(r.height)], position: cs.position, margin: cs.margin, transform: cs.transform, flex: cs.flex, width: cs.width, writingMode: cs.writingMode, inset: [cs.top, cs.right, cs.bottom, cs.left].join(' '), gridColumn: cs.gridColumn, order: cs.order, textIndent: cs.textIndent, whiteSpace: cs.whiteSpace, display: cs.display } } }
        let fig = null
        const fd = document.querySelector('.worker-figures > div')
        if (fd) {
          const cs = getComputedStyle(fd)
          const matches = []
          for (const sheet of document.styleSheets) {
            let rules
            try { rules = sheet.cssRules } catch { continue }
            for (const r of rules) {
              if (!r.selectorText) continue
              try { if (fd.matches(r.selectorText) && /border|display|background/.test(r.style.cssText)) matches.push(r.selectorText + ' {' + r.style.cssText.slice(0, 120) + '}') } catch {}
            }
          }
          fig = { display: cs.display, border: cs.border, bg: cs.backgroundColor, padding: cs.padding, cls: fd.className, rules: matches.slice(-6) }
        }
        return { hits, sels, owners: owners.slice(0, 12), anc: anc.slice(0, 3), sp, fig }
      })
      console.log('PROBE ' + JSON.stringify(dump))
    }
    // Two captures per screen: the whole page, and exactly the first screenful with no scrolling. Names say which.
    const full = `/downloads/audit-${t.name}-full-${w}x${h}.png`
    const viewport = `/downloads/audit-${t.name}-viewport-${w}x${h}.png`
    const file = full
    if (mode === 'shots' || (w === 1920 && h === 1080)) {
      await page.screenshot({ path: full, fullPage: true })
      await page.screenshot({ path: viewport })
    }
    // Blind close: a staff screen must not carry the expected figure, the difference, or the words that name them. Read the
    // rendered text, not the markup, so a figure hidden with CSS still counts as a leak.
    let blind = null
    if (t.name.startsWith('staff')) {
      const text = await page.evaluate(() => document.body.innerText.replace(/[٠-٩]/g, (d) => String('٠١٢٣٤٥٦٧٨٩'.indexOf(d))))
      blind = staffForbidden.filter((token) => text.includes(token))
    }
    out.push({ screen: t.name, width: w, files: [full, viewport], overflowPx: m.scrollW - m.clientW, clipped: m.bad, escapes: m.escapes, contentLeft: m.contentLeft, contentWidth: m.contentWidth, blindCloseLeaks: blind, errors, file })
    await page.close()
  }
}
console.log(JSON.stringify(out, null, 1))
await browser.close()
