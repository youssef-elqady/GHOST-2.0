import { chromium } from 'playwright'
import { mkdirSync } from 'node:fs'

const out = process.argv[2] || '/downloads/pick2'
const base = 'http://127.0.0.1:3100'
mkdirSync(out, { recursive: true })
const W = Number(process.env.W || 1366)
const H = Number(process.env.H || 768)
const ORIGIN = base
const CORS = { 'access-control-allow-origin': ORIGIN, 'access-control-allow-credentials': 'true', 'access-control-allow-headers': '*', 'access-control-allow-methods': 'GET,POST,PUT,DELETE,OPTIONS' }

const AUTH = {
  status: 'authenticated', tokenType: 'Bearer', accessToken: 'stub-token',
  expiresAtUtc: new Date(Date.now() + 3600_000).toISOString(),
  user: { id: 'u1', username: 'amir', fullName: 'Amir Goha', roles: ['Staff'], welcomeName: 'Amir' },
}

const mk = (id, name, isIngredient, unit, stock) => ({ id, name, barcode: null, sku: null, category: isIngredient ? 'خامات' : 'مشروبات ساخنة', unit, salePrice: isIngredient ? 0 : 15, avgCost: 0, stockQuantity: stock, status: 'Active', stockLevel: 'Ok', trackStock: true, staffPrice: null, createdById: 'u1', createdAt: '2026-12-01T10:00:00Z', isIngredient, packSize: null, packName: null, prepSteps: null })
const PRODUCTS = [
  mk('i1', 'بن تركي', true, 'كجم', 2.5), mk('i2', 'لبن', true, 'لتر', 12), mk('i3', 'سكر', true, 'كجم', 8),
  mk('i4', 'أكواب ورقية', true, 'قطعة', 300), mk('i5', 'شاي', true, 'كجم', 3),
  mk('p1', 'شاي بلبن', false, 'كوب', 0), mk('p2', 'قهوة تركي', false, 'كوب', 0), mk('p3', 'الهضبة بيبسي', false, 'قطعة', 0),
]

async function stub(context) {
  await context.route('**/*', async (route) => {
    const req = route.request(); const url = new URL(req.url()); const p = url.pathname
    if (req.method() === 'OPTIONS') return route.fulfill({ status: 204, headers: CORS, body: '' })
    if (!p.startsWith('/api/') && !p.includes('/health/')) return route.fallback()
    const json = (body, status = 200) => route.fulfill({ status, headers: { ...CORS, 'content-type': 'application/json' }, body: JSON.stringify(body) })
    if (p.endsWith('/health/ready') || p.endsWith('/health/live')) return json({ status: 'Ready', databaseReachable: true, migrationsApplied: true })
    if (p === '/api/auth/refresh' || p === '/api/auth/me') return json(AUTH)
    if (p === '/api/products') return json(PRODUCTS)
    if (p === '/api/devices') return json([])
    if (p === '/api/stock-receipts') return json([])
    if (p === '/api/suppliers') return json([])
    if (p === '/api/sessions') return json({ items: [], totalCount: 0, page: 1, pageSize: 50 })
    if (p === '/api/sales') return json({ items: [], totalCount: 0, page: 1, pageSize: 50 })
    if (p === '/api/shifts/current') return json({ message: 'none' }, 404)
    if (p === '/api/business-days/current') return json({ message: 'none' }, 404)
    return json([])
  })
}

const browser = await chromium.launch()
const context = await browser.newContext({ viewport: { width: W, height: H }, deviceScaleFactor: 1, locale: 'ar-EG' })
await stub(context)
const page = await context.newPage()
page.on('pageerror', (e) => console.log('PAGEERROR', e.message.slice(0, 160)))
await page.goto(`${base}/`, { waitUntil: 'networkidle' })
await page.waitForTimeout(1200)
const nav = page.getByRole('button', { name: /توريد المخزون/ }).first()
if (await nav.count()) { await nav.click(); await page.waitForTimeout(800) }
console.log('URL', page.url())

const input = page.locator('#intake-product-search')
await input.scrollIntoViewIfNeeded()
await input.click()
await page.waitForTimeout(400)

const state = () => page.evaluate(() => {
  const list = document.getElementById('intake-product-options')
  const groups = [...document.querySelectorAll('#intake-product-options [role=group]')].map((g) => ({ label: g.getAttribute('aria-label'), rows: [...g.querySelectorAll('[role=option]')].map((b) => b.textContent?.trim().slice(0, 22)) }))
  const active = document.querySelector('#intake-product-options [role=option].is-active')
  const cs = active ? getComputedStyle(active) : null
  return {
    placeholder: document.getElementById('intake-product-search')?.getAttribute('placeholder') ?? null,
    listOpen: Boolean(list),
    options: document.querySelectorAll('#intake-product-options [role=option]').length,
    groups,
    active: active ? { text: active.textContent?.trim().slice(0, 22), background: cs?.backgroundColor, outline: `${cs?.outlineStyle} ${cs?.outlineWidth} ${cs?.outlineColor}` } : null,
  }
})

console.log('DBG', JSON.stringify(await page.evaluate(()=>window.__dbg)));console.log('GEOM', JSON.stringify(await page.evaluate(()=>{const l=document.getElementById('intake-product-options');const base=l.getBoundingClientRect().top-l.scrollTop;return {mh:l.style.maxHeight,ch:l.clientHeight,sh:l.scrollHeight,slots:[...l.querySelectorAll('[data-testid^="intake-group-"],[role="option"]')].map(e=>{const r=e.getBoundingClientRect();return [e.textContent.slice(0,6),Math.round(r.top-base),Math.round(r.bottom-base)]})}})))
console.log('OPEN_EMPTY', JSON.stringify(await state()))
await page.screenshot({ path: `${out}/1-list-open-${W}x${H}.png` })

for (const top of [0, 40, 100, 150, 200, 9999]) {
  const r = await page.evaluate(async (t) => {
    const l = document.getElementById('intake-product-options'); l.scrollTop = t
    await new Promise((res) => setTimeout(res, 300))
    const lr = l.getBoundingClientRect()
    const els = [...l.querySelectorAll('[data-testid^="intake-group-"],[role="option"]')].filter((e) => { const r = e.getBoundingClientRect(); return r.bottom > lr.top + 1 && r.top < lr.bottom - 1 })
    const last = els[els.length - 1]
    const lrct = last.getBoundingClientRect()
    return { asked: t, st: Math.round(l.scrollTop), lastIsHeader: last.dataset.testid?.startsWith('intake-group-') ?? false, lastVisiblePx: Math.round(Math.min(lrct.bottom, lr.bottom) - Math.max(lrct.top, lr.top)) }
  }, top)
  console.log('SCROLLPOS', JSON.stringify(r))
}
await page.evaluate(() => { document.getElementById('intake-product-options').scrollTop = 0 })
await page.waitForTimeout(300)
await page.keyboard.press('ArrowDown')
await page.keyboard.press('ArrowDown')
await page.waitForTimeout(250)
console.log('AFTER_2_DOWN', JSON.stringify(await state()))
await page.screenshot({ path: `${out}/2-highlight-${W}x${H}.png` })

// typing narrows: شاي must reach both the خامة and the ready-made drink
await input.fill('')
await input.type('شاي', { delay: 40 })
await page.waitForTimeout(350)
console.log('TYPED_SHAY', JSON.stringify(await state()))
await page.screenshot({ path: `${out}/3-typed-${W}x${H}.png` })

await page.keyboard.press('ArrowDown')
await page.waitForTimeout(150)
await page.keyboard.press('Enter')
await page.waitForTimeout(400)
console.log('PICKED', JSON.stringify(await page.evaluate(() => document.querySelector('[data-testid=intake-picked]')?.textContent ?? null)))
await page.screenshot({ path: `${out}/4-picked-${W}x${H}.png` })
await browser.close()
