import { chromium } from 'playwright'
import { createHash } from 'node:crypto'
import { readFileSync } from 'node:fs'
const base = 'http://127.0.0.1:3100'
const mode = process.argv[2] // real | auto-dark | auto-light
const browser = await chromium.launch()
const ctx = await browser.newContext({ viewport: { width: 1366, height: 768 }, colorScheme: 'light' })
await ctx.route('**/*', async (route) => {
  const u = new URL(route.request().url())
  if (u.pathname.startsWith('/api/') || u.pathname.includes('/health/')) {
    const h = { 'access-control-allow-origin': base, 'content-type': 'application/json' }
    if (route.request().method() === 'OPTIONS') return route.fulfill({ status: 204, headers: { ...h, 'access-control-allow-headers': '*', 'access-control-allow-methods': '*' }, body: '' })
    return route.fulfill({ status: 200, headers: h, body: '[]' })
  }
  if (u.pathname.startsWith('/_next/static/chunks/') && u.pathname.endsWith('.js')) await new Promise((r) => setTimeout(r, 2500))
  return route.fallback()
})
const page = await ctx.newPage()
if (mode === 'real') await page.addInitScript(() => { Object.defineProperty(Navigator.prototype, 'webdriver', { get: () => false }) })
if (mode === 'auto-light') await page.addInitScript(() => { try { localStorage.setItem('ghost-theme', 'light') } catch {} })
await page.goto(base + '/', { waitUntil: 'commit' })
await page.waitForTimeout(900)
const state = await page.evaluate(() => {
  const pts = [[2, 2], [683, 384], [1360, 760], [100, 700]].map(([x, y]) => { const e = document.elementFromPoint(x, y); return e ? (e.className?.toString().split(' ')[0] || e.tagName) : null })
  const chrome = ['.sidebar', '.topbar', '.app-shell', 'nav', 'header', 'aside'].filter((q) => document.querySelector(q)).length
  return { readyState: document.readyState, htmlClass: document.documentElement.className, dataSplash: document.documentElement.getAttribute('data-splash'), scriptsLoaded: [...document.scripts].filter((s) => s.src).length, appChromeElements: chrome, elementsAtCornersAndCenter: pts, bodyBg: getComputedStyle(document.body).backgroundColor, colorScheme: getComputedStyle(document.documentElement).colorScheme, visibleText: document.body.innerText.replace(/\s+/g, ' ').slice(0, 60) }
})
console.log(mode, JSON.stringify(state))
const f = `/downloads/splash/frame-0.9s-${mode}.png`
await page.screenshot({ path: f })
console.log('sha256', createHash('sha256').update(readFileSync(f)).digest('hex'), f)
await browser.close()
