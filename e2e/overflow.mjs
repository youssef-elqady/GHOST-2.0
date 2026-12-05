import { chromium } from 'playwright'
const base = process.env.E2E_WEB_URL ?? 'http://localhost:3000'
const widths = [[1920,1080],[1600,813],[1440,813],[1366,768],[1280,720],[1093,614]]
const pages = ['/admin/shifts','/admin/expenses','/admin/sales']
const browser = await chromium.launch()
const out = []
for (const [w,h] of widths) {
  for (const path of pages) {
    const page = await browser.newPage({ viewport: { width: w, height: h } })
    await page.route('**/health/**', (route) => route.fulfill({ status: 200, contentType: 'application/json', body: '{"status":"ready"}' }))
    await page.route('**/api/**', (route) => {
      const url = route.request().url()
      if (url.includes('/auth/refresh')) return route.fulfill({ status: 200, contentType: 'application/json', body: JSON.stringify({ status: 'authenticated', tokenType: 'Bearer', accessToken: 'probe', expiresAtUtc: new Date(Date.now()+3600e3).toISOString(), user: { id: 'u1', username: 'admin', fullName: 'مدير النظام', roles: ['Admin'], welcomeName: null } }) })
      return route.fulfill({ status: 200, contentType: 'application/json', body: route.request().method() === 'GET' ? '{"items":[],"total":0}' : '{}' })
    })
    await page.goto(base + path, { waitUntil: 'load', timeout: 120000 })
    await page.waitForTimeout(2500)
    // open the finance submenu group if present
    const group = page.locator('.admin-nav-group-head', { hasText: 'المالية' }).first()
    if (await group.count()) { await group.click().catch(()=>{}); await page.waitForTimeout(400) }
    const m = await page.evaluate(() => {
      const d = document.documentElement
      const vw = window.innerWidth
      const bad = []
      for (const el of document.querySelectorAll('body *')) {
        const r = el.getBoundingClientRect()
        if (r.width > 0 && (r.right > vw + 1 || r.left < -1)) bad.push({ sel: el.className && typeof el.className === 'string' ? el.className.split(' ').slice(0,2).join('.') : el.tagName, tag: el.tagName, left: Math.round(r.left), right: Math.round(r.right), w: Math.round(r.width) })
        if (bad.length >= 6) break
      }
      return { vw, scrollW: d.scrollWidth, clientW: d.clientWidth, bodyScrollW: document.body.scrollWidth, bad }
    })
    out.push({ path, w, h, ...m })
    if (path === '/admin/shifts') await page.screenshot({ path: `/downloads/overflow-${w}x${h}.png` })
    await page.close()
  }
}
console.log(JSON.stringify(out, null, 1))
await browser.close()
