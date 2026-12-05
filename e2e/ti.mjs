import { chromium } from 'playwright'
import { mkdirSync } from 'node:fs'

const out = process.argv[2] || '/downloads/intake'
const base = 'http://127.0.0.1:3100'
mkdirSync(out, { recursive: true })
const W = Number(process.env.W || 1600)
const H = Number(process.env.H || 813)
const ORIGIN = 'http://127.0.0.1:3100'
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
  mk('p1', 'شاي', false, 'كوب', 0), mk('p2', 'قهوة تركي', false, 'كوب', 0), mk('p3', 'الهضبة بيبسي', false, 'قطعة', 0),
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
await page.waitForTimeout(1500)
const nav = page.getByRole('button', { name: /توريد المخزون/ }).first()
console.log('NAVCOUNT', await nav.count())
if (await nav.count()) { await nav.click(); await page.waitForTimeout(800) }
await page.screenshot({ path: `${out}/0-page.png` })
console.log('URL', page.url())
console.log('TEXT', (await page.evaluate(() => document.body.innerText)).slice(0, 300).replace(/\n+/g, ' | '))
const input = page.locator('#intake-product-search')
await input.scrollIntoViewIfNeeded()
await input.click()
await page.waitForTimeout(400)
await page.screenshot({ path: `${out}/1-intake-picker-open.png` })
const openState = await page.evaluate(() => {
  const list = document.getElementById('intake-product-options')
  const groups = [...document.querySelectorAll('#intake-product-options [role=group]')].map((g) => ({ label: g.getAttribute('aria-label'), rows: g.querySelectorAll('[role=option]').length }))
  return {
    labelText: document.querySelector('label[for=intake-product-search]')?.textContent ?? null,
    placeholder: document.getElementById('intake-product-search')?.getAttribute('placeholder') ?? null,
    listOpen: Boolean(list), options: document.querySelectorAll('#intake-product-options [role=option]').length,
    groups, listBox: list ? { h: Math.round(list.getBoundingClientRect().height), top: Math.round(list.getBoundingClientRect().top) } : null,
  }
})
console.log('OPEN', JSON.stringify(openState, null, 1))
await page.keyboard.press('ArrowDown'); await page.keyboard.press('ArrowDown'); await page.waitForTimeout(200)
await page.keyboard.press('Enter'); await page.waitForTimeout(500)
await page.screenshot({ path: `${out}/2-intake-picked.png` })
const picked = await page.evaluate(() => document.querySelector('[data-testid=intake-picked]')?.textContent ?? null)
console.log('PICKED', JSON.stringify(picked))
await browser.close()
