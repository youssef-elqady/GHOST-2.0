import { chromium } from 'playwright'
const base = 'http://127.0.0.1:3100'
const automated = process.argv[2] !== 'real'
const browser = await chromium.launch(automated ? {} : { args: ['--disable-blink-features=AutomationControlled', '--autoplay-policy=no-user-gesture-required'] })
const ctx = await browser.newContext({ viewport: { width: 1366, height: 768 } })
await ctx.route('**/*', async (route) => {
  const u = new URL(route.request().url())
  if (u.pathname.startsWith('/api/') || u.pathname.includes('/health/')) {
    const h = { 'access-control-allow-origin': base, 'content-type': 'application/json' }
    if (route.request().method() === 'OPTIONS') return route.fulfill({ status: 204, headers: { ...h, 'access-control-allow-headers': '*', 'access-control-allow-methods': '*' }, body: '' })
    return route.fulfill({ status: 200, headers: h, body: '[]' })
  }
  if (u.pathname.startsWith('/_next/static/chunks/') && u.pathname.endsWith('.js')) await new Promise((r) => setTimeout(r, 2500)) // a slow PC: the app's JS arrives late
  return route.fallback()
})
const page = await ctx.newPage()
if (!automated) await page.addInitScript(() => { Object.defineProperty(Navigator.prototype, 'webdriver', { get: () => false }) })
await page.addInitScript(() => { document.addEventListener('DOMContentLoaded', () => { window.__dcl = { splashAttr: document.documentElement.getAttribute('data-splash'), splashDisplay: getComputedStyle(document.querySelector('.opening-splash') ?? document.body).display } }) })
const t0 = Date.now()
await page.goto(base + '/', { waitUntil: 'commit' })
await page.waitForSelector('html', { state: 'attached' })
await page.waitForTimeout(900)
const early = await page.evaluate(() => ({ attr: document.documentElement.getAttribute('data-splash'), splash: (() => { const s = document.querySelector('.opening-splash'); if (!s) return null; const r = s.getBoundingClientRect(); return { display: getComputedStyle(s).display, w: Math.round(r.width), h: Math.round(r.height) } })(), appShell: !!document.querySelector('.app-shell'), dcl: window.__dcl ?? null, bodyText: document.body.innerText.slice(0, 30) }))
console.log('EARLY(0.9s, JS still delayed)', JSON.stringify(early))
await page.screenshot({ path: `/downloads/splash/early-${automated ? 'webdriver' : 'real'}.png` })
const dev = await page.evaluate(async () => (await navigator.mediaDevices.enumerateDevices()).map((d) => d.kind))
console.log('DEVICES', JSON.stringify(dev))
let gone = null
for (let i = 0; i < 80; i++) { const has = await page.evaluate(() => !!document.querySelector('.opening-splash') && getComputedStyle(document.querySelector('.opening-splash')).display !== 'none'); if (!has && i > 3) { gone = Date.now() - t0; break } await page.waitForTimeout(250) }
console.log('SPLASH_GONE_AFTER_MS', gone, 'attrAfter', await page.evaluate(() => document.documentElement.getAttribute('data-splash')))
await page.screenshot({ path: `/downloads/splash/late-${automated ? 'webdriver' : 'real'}.png` })
await browser.close()
