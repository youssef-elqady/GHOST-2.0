import { expect, test, type Page } from '@playwright/test'

// A browser that still holds the refresh cookie from before the admin/staff cookie split, and
// mismatched cookie states, must never ping-pong between "/" and "/admin". Real API, throwaway DB.
const pw = process.env.E2E_PASSWORD ?? ''
const API = 'http://localhost:5153'

/** Logs in from the web origin like the old client did (no portal header unless given): sets the cookie in the browser. */
async function rawLogin(page: Page, user: string, portal?: 'admin') {
  await page.goto('/admin/login')
  const status = await page.evaluate(async ({ API, user, pw, portal }) => {
    const r = await fetch(`${API}/api/auth/login`, {
      method: 'POST', credentials: 'include',
      headers: { 'Content-Type': 'application/json', 'X-GHOST-Request': '1', ...(portal ? { 'X-GHOST-Portal': portal } : {}) },
      body: JSON.stringify({ username: user, password: pw }),
    })
    return r.status
  }, { API, user, pw, portal })
  expect(status).toBe(200)
}

function countNavigations(page: Page) {
  let n = 0
  page.on('framenavigated', (f) => { if (f === page.mainFrame()) n++ })
  return () => n
}

test('old-style admin cookie (no portal): opening / lands on /admin and stays there', async ({ browser }) => {
  const ctx = await browser.newContext()
  const page = await ctx.newPage()
  await rawLogin(page, 'e2e_admin')
  const navs = countNavigations(page)
  await page.goto('/')
  await expect(page).toHaveURL(/\/admin$/, { timeout: 20_000 })
  await expect(page.getByRole('button', { name: 'تسجيل الخروج' })).toBeVisible()
  await page.waitForTimeout(6000)
  await expect(page).toHaveURL(/\/admin$/)
  expect(navs()).toBeLessThanOrEqual(4)
  await page.screenshot({ path: 'test-results/zz5-old-cookie-admin.png', fullPage: true })
  await ctx.close()
})

test('mismatched cookies (admin in the staff cookie, staff in the admin cookie) never loop', async ({ browser }) => {
  const ctx = await browser.newContext()
  const page = await ctx.newPage()
  await rawLogin(page, 'e2e_admin')               // staff-name cookie holds an Admin session
  await rawLogin(page, 'e2e_staff', 'admin')      // admin-name cookie holds a Staff session
  const navs = countNavigations(page)
  await page.goto('/')
  await page.waitForTimeout(10_000)
  expect(navs()).toBeLessThanOrEqual(8)
  await page.screenshot({ path: 'test-results/zz5-mismatched-cookies.png', fullPage: true })
  await ctx.close()
})
