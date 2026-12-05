import { chromium } from 'playwright'
const browser = await chromium.launch()
const ctx = await browser.newContext({ viewport: { width: 1366, height: 768 }, locale: 'ar-EG' })
await ctx.route('**/*', async (route) => {
  const u = new URL(route.request().url()); const p = u.pathname
  if (!p.startsWith('/api/') && !p.includes('/health/')) return route.fallback()
  if (p === '/api/auth/refresh' || p === '/api/auth/me') {
    const AUTH = { status: 'authenticated', tokenType: 'Bearer', accessToken: 'stub-token', expiresAtUtc: new Date(Date.now() + 3600000).toISOString(), user: { id: 'u1', username: 'e2e_staff', fullName: 'E2E Staff', roles: ['Staff'], welcomeName: 'E2E' } }
    return route.fulfill({ status: 200, headers: { 'content-type': 'application/json' }, body: JSON.stringify(AUTH) })
  }
  return route.fulfill({ status: 200, headers: { 'content-type': 'application/json' }, body: '[]' })
})
const page = await ctx.newPage()
await page.goto('http://127.0.0.1:3100/', { waitUntil: 'domcontentloaded' })
await page.waitForTimeout(1500)
const state = await page.evaluate(() => ({ webdriver: navigator.webdriver, splash: Boolean(document.querySelector('.opening-splash')), seen: sessionStorage.getItem('ghost-opening-splash-seen') }))
console.log('GUARD', JSON.stringify(state))
await browser.close()
