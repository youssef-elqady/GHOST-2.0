import { expect, test, type Page } from '@playwright/test'

// 1) A shift stays open across logout and a new login (power cut, wrong logout).
// 2) Admin and staff signed in at the same time in one browser must not log each other out or swap roles.
// Real API, throwaway DB (CI only).
const pw = process.env.E2E_PASSWORD ?? ''
const API = 'http://localhost:5153'
const H = { 'X-GHOST-Request': '1' }

async function login(page: Page, start: string, user: string) {
  await page.goto(start)
  await page.getByPlaceholder('اسم المستخدم').fill(user)
  await page.getByPlaceholder('كلمة المرور').fill(pw)
  await page.getByRole('button', { name: 'تسجيل الدخول' }).click()
}

test('shift survives logout and a new login', async ({ page, request }) => {
  test.setTimeout(120_000)
  const adminTok = (await (await request.post(`${API}/api/auth/login`, { data: { username: 'e2e_admin', password: pw }, headers: H })).json()).accessToken
  const today = new Date().toISOString().slice(0, 10)
  await request.post(`${API}/api/business-days`, { data: { businessDate: today }, headers: { Authorization: `Bearer ${adminTok}` } })

  await login(page, '/', 'e2e_staff')
  await expect(page.getByText('E2E Staff').first()).toBeVisible()
  await page.getByText('شيفتي').first().click()
  const openBtn = page.getByRole('button', { name: 'فتح الشيفت' })
  // Opening takes no typing (owner, 19:13; blind close, 5 Dec 2026): there is no cash input to fill.
  if (await openBtn.count()) { await expect(page.locator('input[inputmode="decimal"]')).toHaveCount(0); await openBtn.click() }
  await expect(page.getByText('شيفت مفتوح').first()).toBeVisible()
  await page.screenshot({ path: 'test-results/zz4-shift-before-logout.png', fullPage: true })

  await page.locator('button.logout').click()
  await expect(page.getByPlaceholder('اسم المستخدم')).toBeVisible()

  await login(page, '/', 'e2e_staff')
  await expect(page.getByText('E2E Staff').first()).toBeVisible()
  await page.getByText('شيفتي').first().click()
  await expect(page.getByText('شيفت مفتوح').first()).toBeVisible()
  await expect(page.getByRole('button', { name: 'فتح الشيفت' })).toHaveCount(0)
  await page.screenshot({ path: 'test-results/zz4-shift-after-relogin.png', fullPage: true })
})

test('admin and staff in the same browser do not interfere', async ({ browser }) => {
  test.setTimeout(120_000)
  const ctx = await browser.newContext()
  const a = await ctx.newPage()
  await login(a, '/admin/login', 'e2e_admin')
  await a.waitForURL(/\/admin$/)
  const s = await ctx.newPage()
  await login(s, '/', 'e2e_staff')
  await expect(s.getByText('E2E Staff').first()).toBeVisible()

  await a.reload()
  await expect(a).toHaveURL(/\/admin$/)
  await expect(a.getByRole('button', { name: 'تسجيل الخروج' })).toBeVisible()
  await s.reload()
  await expect(s.getByText('E2E Staff').first()).toBeVisible()
  await a.screenshot({ path: 'test-results/zz4-admin-with-staff-open.png', fullPage: true })
  await s.screenshot({ path: 'test-results/zz4-staff-with-admin-open.png', fullPage: true })

  // staff logs out: the admin must stay signed in
  await s.locator('button.logout').click()
  await a.reload()
  await expect(a).toHaveURL(/\/admin$/)
  await expect(a.getByRole('button', { name: 'تسجيل الخروج' })).toBeVisible()
  await ctx.close()
})
