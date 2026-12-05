
import { chromium } from 'playwright'
import { mkdirSync, readFileSync } from 'node:fs'
const out = process.argv[2] || '/tmp/sp'
const base = 'http://127.0.0.1:3100'
mkdirSync(out, { recursive: true })
const CORS = { 'access-control-allow-origin': base, 'access-control-allow-credentials': 'true', 'access-control-allow-headers': '*', 'access-control-allow-methods': 'GET,POST,PUT,DELETE,OPTIONS' }
// Every API answer replayed from the failed CI run's own trace, so the screen is the screen the suite saw.
const raw = JSON.parse(readFileSync('/tmp/routes.json', 'utf8'))
const byKey = new Map(), byPath = new Map()
for (const [url, info] of Object.entries(raw)) {
  const u = new URL(url)
  byKey.set(u.pathname + u.search, info.body)
  if (!byPath.has(u.pathname)) byPath.set(u.pathname, info.body)
}
async function stub(context) {
  await context.route('**/*', async (route) => {
    const req = route.request(); const u = new URL(req.url()); const p = u.pathname
    if (req.method() === 'OPTIONS') return route.fulfill({ status: 204, headers: CORS, body: '' })
    if (!p.startsWith('/api/') && !p.includes('/health/')) return route.fallback()
    if (p.endsWith('/health/ready') || p.endsWith('/health/live')) return route.fulfill({ status: 200, headers: { ...CORS, 'content-type': 'application/json' }, body: JSON.stringify({ status: 'Ready', databaseReachable: true, migrationsApplied: true }) })
    if (p === '/api/auth/refresh' || p === '/api/auth/me') {
      const AUTH = { status: 'authenticated', tokenType: 'Bearer', accessToken: 'stub-token', expiresAtUtc: new Date(Date.now() + 3600_000).toISOString(), user: { id: '9c8bcee0-9b89-4040-a0da-0c892b0f5fad', username: 'e2e_staff', fullName: 'E2E Staff', roles: ['Staff'], welcomeName: 'E2E' } }
      return route.fulfill({ status: 200, headers: { ...CORS, 'content-type': 'application/json' }, body: JSON.stringify(AUTH) })
    }
    const body = byKey.get(p + u.search) ?? byPath.get(p)
    if (body === undefined) return route.fulfill({ status: 200, headers: { ...CORS, 'content-type': 'application/json' }, body: '[]' })
    return route.fulfill({ status: 200, headers: { ...CORS, 'content-type': 'application/json' }, body })
  })
}
const MEASURE = () => {
  const inView = (el) => {
    if (!el) return null
    const r = el.getBoundingClientRect()
    const w = Math.max(0, Math.min(r.right, innerWidth) - Math.max(r.left, 0))
    const h = Math.max(0, Math.min(r.bottom, innerHeight) - Math.max(r.top, 0))
    const area = r.width * r.height
    return { top: Math.round(r.top), bottom: Math.round(r.bottom), h: Math.round(r.height), ratio: area ? Math.round((w * h) / area * 100) / 100 : 0 }
  }
  const byText = (t) => [...document.querySelectorAll('button')].find((b) => (b.textContent || '').trim() === t)
  const modal = document.querySelector('.session-modal')
  const backdrop = document.querySelector('.modal-backdrop')
  const cs = modal ? getComputedStyle(modal) : null
  return {
    modalH: modal ? Math.round(modal.getBoundingClientRect().height) : null,
    modalScrollH: modal ? modal.scrollHeight : null,
    modalOverflowY: cs ? cs.overflowY : null,
    backdropOverflowY: backdrop ? getComputedStyle(backdrop).overflowY : null,
    end: inView(byText('إنهاء الجلسة')),
    transfer: inView(byText('نقل الجلسة')),
    docScroll: document.documentElement.scrollHeight,
  }
}
const browser = await chromium.launch()
const context = await browser.newContext({ viewport: { width: 1280, height: 720 }, deviceScaleFactor: 1, locale: 'ar-EG' })
await stub(context)
const page = await context.newPage()
page.on('pageerror', (e) => console.log('PAGEERROR', e.message.slice(0, 200)))
await page.goto(base + '/', { waitUntil: 'networkidle' })
await page.waitForTimeout(1200)
await page.getByRole('button', { name: /الأجهزة والجلسات/ }).first().click()
await page.waitForTimeout(1200)
const card = page.locator('button.device-card', { hasText: 'قيد التشغيل' }).first()
console.log('CARDCOUNT', await page.locator('button.device-card').count(), 'playing', await card.count())
if (await card.count()) { await card.click(); await page.waitForTimeout(2000) }
console.log('DIALOGS', await page.getByRole('dialog').count())
await page.screenshot({ path: out + '/1-new-css.png' })
console.log('NEW', JSON.stringify(await page.evaluate(MEASURE)))
await page.addStyleTag({ content: '.modal-backdrop{height:auto;overflow-y:visible;overscroll-behavior:auto}.session-modal{height:100dvh;min-height:0}' })
await page.waitForTimeout(400)
await page.screenshot({ path: out + '/2-old-css.png' })
console.log('OLD', JSON.stringify(await page.evaluate(MEASURE)))
await page.addStyleTag({ content: '.session-modal{height:auto;min-height:100dvh}.modal-backdrop{height:100dvh;overflow-y:auto}' })
await page.waitForTimeout(300)
console.log('NEW2', JSON.stringify(await page.evaluate(MEASURE)))
await browser.close()
