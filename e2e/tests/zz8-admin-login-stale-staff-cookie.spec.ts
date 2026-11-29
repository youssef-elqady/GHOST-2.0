import { expect, test, type Page } from '@playwright/test'

// Regression: an admin signs in on the staff entry ("/") while the browser still holds a STAFF refresh token in the admin
// cookie slot. The admin screen read that slot first, saw a staff user and sent the browser back to "/", which sent the
// admin to "/admin" again. Real API, throwaway DB (CI only).
const pw = process.env.E2E_PASSWORD ?? ''
const API = 'http://localhost:5153'
const H = { 'X-GHOST-Request': '1' }

async function staffRefreshValue(request: import('@playwright/test').APIRequestContext) {
  const r = await request.post(`${API}/api/auth/login`, { data: { username: 'e2e_staff', password: pw }, headers: H })
  expect(r.status()).toBe(200)
  const raw = r.headersArray().filter((h) => h.name.toLowerCase() === 'set-cookie').map((h) => h.value).find((v) => v.startsWith('ghost_refresh='))
  expect(raw, 'login sets the staff refresh cookie').toBeTruthy()
  return raw!.split(';')[0].split('=').slice(1).join('=')
}

async function signInAtStaffEntry(page: Page, user: string) {
  await page.goto('/')
  await page.getByPlaceholder('اسم المستخدم').fill(user)
  await page.getByPlaceholder('كلمة المرور').fill(pw)
  await page.getByRole('button', { name: 'تسجيل الدخول' }).click()
}

test('admin signing in on "/" with a stale staff token in the admin cookie slot lands on /admin and stays', async ({ browser, request }) => {
  test.setTimeout(90_000)
  const ctx = await browser.newContext()
  const value = await staffRefreshValue(request)
  await ctx.addCookies([{ name: 'ghost_refresh_admin', value, domain: 'localhost', path: '/api/auth', httpOnly: true, secure: false, sameSite: 'Lax' }])
  const page = await ctx.newPage()
  let navs = 0
  page.on('framenavigated', (f) => { if (f === page.mainFrame()) navs++ })
  await signInAtStaffEntry(page, 'e2e_admin')
  await expect(page).toHaveURL(/\/admin$/, { timeout: 20_000 })
  await expect(page.getByRole('button', { name: 'تسجيل الخروج' })).toBeVisible()
  await page.waitForTimeout(6000)
  await expect(page).toHaveURL(/\/admin$/)
  expect(navs).toBeLessThanOrEqual(6)
  // a reload must restore the admin, not the staff user
  await page.reload()
  await expect(page.getByRole('button', { name: 'تسجيل الخروج' })).toBeVisible({ timeout: 20_000 })
  await expect(page).toHaveURL(/\/admin$/)
  await page.screenshot({ path: 'test-results/zz8-admin-after-stale-cookie.png', fullPage: true })
  await ctx.close()
})
