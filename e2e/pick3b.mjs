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
  ...Array.from({ length: 12 }, (_, i) => mk('r' + i, 'مشروب ' + (i + 1), false, 'قطعة', i)),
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

const input = page.getByLabel('الخامة أو المنتج', { exact: true })
await input.scrollIntoViewIfNeeded()
await input.click()
await page.waitForTimeout(400)
const state = () => page.evaluate(() => {
  const l = document.getElementById('intake-product-options')
  const tabs = [...document.querySelectorAll('#intake-product-options')].length ? [...document.querySelectorAll('.intake-tabs [role=tab]')].map((t) => ({ t: t.querySelector('span')?.textContent, n: t.querySelector('b')?.textContent, sel: t.getAttribute('aria-selected') })) : []
  const rows = [...l.querySelectorAll('[role=option]')].map((b) => b.querySelector('span')?.textContent)
  const act = l.querySelector('.is-active')
  const box = l.getBoundingClientRect()
  return { tabs, rowCount: rows.length, first: rows[0], last: rows[rows.length - 1], active: act?.querySelector('span')?.textContent ?? null, scrolls: l.scrollHeight > l.clientHeight, box: [Math.round(box.top), Math.round(box.height)], docScrollW: document.documentElement.scrollWidth, clientW: document.documentElement.clientWidth }
})
const tag = `${W}x${H}`
console.log('OPEN', JSON.stringify(await state()))
await page.screenshot({ path: `${out}/t1-open-${tag}.png` })
await page.keyboard.press('ArrowDown'); await page.keyboard.press('ArrowDown'); await page.waitForTimeout(200)
console.log('DOWN2', JSON.stringify(await state()))
await page.keyboard.press('ArrowLeft'); await page.waitForTimeout(250)
console.log('SWITCH_KEY', JSON.stringify(await state()))
await page.keyboard.press('ArrowDown'); await page.waitForTimeout(150)
await page.screenshot({ path: `${out}/t2-ready-${tag}.png` })
await page.getByTestId('intake-group-خامات').click(); await page.waitForTimeout(250)
console.log('CLICK_BACK', JSON.stringify(await state()))
await input.fill(''); await input.type('شاي', { delay: 40 }); await page.waitForTimeout(300)
console.log('TYPED_SHAY', JSON.stringify(await state()))
await input.fill(''); await input.type('بيبسي', { delay: 40 }); await page.waitForTimeout(300)
console.log('TYPED_PEPSI_JUMPS', JSON.stringify(await state()))
await page.screenshot({ path: `${out}/t3-typed-${tag}.png` })
await page.keyboard.press('ArrowDown'); await page.keyboard.press('Enter'); await page.waitForTimeout(300)
console.log('PICKED', JSON.stringify(await page.evaluate(() => document.querySelector('[data-testid=intake-picked]')?.textContent ?? null)))
await browser.close()
