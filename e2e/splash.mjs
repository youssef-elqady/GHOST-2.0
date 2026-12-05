
import { chromium } from 'playwright'
import { mkdirSync, readFileSync } from 'node:fs'
const out = process.argv[2] || '/tmp/splash'
mkdirSync(out, { recursive: true })
const base = 'http://127.0.0.1:3100'
const CORS = { 'access-control-allow-origin': base, 'access-control-allow-credentials': 'true', 'access-control-allow-headers': '*', 'access-control-allow-methods': 'GET,POST,PUT,DELETE,OPTIONS' }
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
  const de = document.documentElement
  const splash = document.querySelector('.opening-splash')
  const card = document.querySelector('.opening-splash__card')
  const shell = document.querySelector('.app-shell') || document.querySelector('main') || document.querySelector('.content-area')
  const rect = (el) => el ? { top: Math.round(el.getBoundingClientRect().top), left: Math.round(el.getBoundingClientRect().left), w: Math.round(el.getBoundingClientRect().width), h: Math.round(el.getBoundingClientRect().height) } : null
  return {
    webdriver: navigator.webdriver,
    splashOpen: Boolean(splash),
    splash: rect(splash), card: rect(card),
    splashOverflow: splash ? getComputedStyle(splash).overflow : null,
    splashPosition: splash ? getComputedStyle(splash).position : null,
    bodyOverflow: getComputedStyle(document.body).overflow,
    hScroll: de.scrollWidth > de.clientWidth ? { scrollWidth: de.scrollWidth, clientWidth: de.clientWidth } : 'none',
    vScroll: de.scrollHeight > de.clientHeight ? { scrollHeight: de.scrollHeight, clientHeight: de.clientHeight } : 'none',
    shell: rect(shell),
  }
}
const browser = await chromium.launch({ args: ['--disable-blink-features=AutomationControlled'] })
for (const [w, h] of [[1366, 768], [1280, 720]]) {
  const context = await browser.newContext({ viewport: { width: w, height: h }, deviceScaleFactor: 1, locale: 'ar-EG' })
  await stub(context)
  const page = await context.newPage()
  await page.goto(base + '/', { waitUntil: 'domcontentloaded' })
  await page.waitForTimeout(1200)
  console.log('SPLASH ' + w + 'x' + h, JSON.stringify(await page.evaluate(MEASURE)))
  await page.screenshot({ path: out + '/splash-' + w + 'x' + h + '.png' })
  await page.keyboard.press('Escape')
  await page.waitForTimeout(900)
  console.log('AFTER ' + w + 'x' + h, JSON.stringify(await page.evaluate(MEASURE)))
  await page.screenshot({ path: out + '/after-' + w + 'x' + h + '.png' })
  await context.close()
}
// the browser suite must never see it: default Playwright reports navigator.webdriver = true
const ctx2 = await browser.newContext({ viewport: { width: 1366, height: 768 }, locale: 'ar-EG' })
await stub(ctx2)
const p2 = await ctx2.newPage()
await p2.goto(base + '/', { waitUntil: 'domcontentloaded' })
await p2.waitForTimeout(1200)
console.log('GUARD', JSON.stringify(await p2.evaluate(() => ({ webdriver: navigator.webdriver, splash: Boolean(document.querySelector('.opening-splash')) }))))
await ctx2.close()
await browser.close()
