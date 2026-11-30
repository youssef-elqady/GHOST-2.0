import { test, type Page } from '@playwright/test'
import { API, pw, settle } from './support/helpers'
import { writeFileSync } from 'node:fs'

// Read-only, seeded data, real API + SQL Server. Phone width (390x844). It records pages that scroll sideways
// into test-results/mobile-overflow.json and takes screenshots; it does not fail on layout yet (a report first, an assertion once fixed).
const results: { page: string; viewport: number; scrollWidth: number; offenders: string[] }[] = []

async function measure(page: Page, name: string) {
  await settle(page)
  const r = await page.evaluate(() => {
    const vw = document.documentElement.clientWidth
    const bad: string[] = []
    document.querySelectorAll('body *').forEach((el) => {
      const b = el.getBoundingClientRect()
      if (b.width > 0 && (b.right > vw + 1 || b.left < -1) && bad.length < 8) bad.push(`${el.tagName.toLowerCase()}.${String((el as HTMLElement).className).slice(0, 40)}`)
    })
    return { vw, sw: document.documentElement.scrollWidth, bad }
  })
  results.push({ page: name, viewport: r.vw, scrollWidth: r.sw, offenders: r.bad })
  await page.screenshot({ path: `test-results/mobile-${name}.png`, fullPage: true })
  await page.locator(".sales-result-card, .admin-data-table").first().scrollIntoViewIfNeeded().catch(() => undefined)
  await page.screenshot({ path: `test-results/mobile-${name}-view.png`, fullPage: false })
}

test('phone width: staff and admin screens', async ({ browser }) => {
  test.setTimeout(240_000)
  const ctx = await browser.newContext({ viewport: { width: 390, height: 844 }, isMobile: true, hasTouch: true })
  const page = await ctx.newPage()
  await page.goto('/')
  await page.getByPlaceholder('اسم المستخدم').fill('e2e_staff')
  await page.getByPlaceholder('كلمة المرور').fill(pw)
  await page.getByRole('button', { name: 'تسجيل الدخول' }).click()
  await page.getByText('E2E Staff').first().waitFor()
  await measure(page, 'staff-home')
  const navNames: [string, RegExp][] = [['devices', /الأجهزة والجلسات/], ['pos', /الطلبات والمنتجات/], ['invoices', /الفواتير والمدفوعات/], ['shift', /شيفتي/]]
  for (const [key, re] of navNames) {
    await page.getByRole('button', { name: 'فتح القائمة' }).click()
    await page.waitForTimeout(400)
    await page.getByRole('button', { name: re }).first().click({ timeout: 8000 })
    await page.waitForTimeout(400)
    await measure(page, `staff-${key}`)
    if (key === 'pos') {
      // Client-side cart only (nothing is saved): the floating cart bar must show on a phone.
      await page.locator('button.pos-card:not([disabled])').first().click().catch(() => undefined)
      await page.waitForTimeout(500)
      await page.screenshot({ path: 'test-results/mobile-pos-cart-bar.png' })
    }
  }
  await ctx.close()

  const actx = await browser.newContext({ viewport: { width: 390, height: 844 }, isMobile: true, hasTouch: true })
  const a = await actx.newPage()
  await a.goto('/admin/login')
  await a.getByPlaceholder('اسم المستخدم').fill('e2e_admin')
  await a.getByPlaceholder('كلمة المرور').fill(pw)
  await a.getByRole('button', { name: 'تسجيل الدخول' }).click()
  await a.waitForURL(/\/admin$/)
  await measure(a, 'admin-overview')
  for (const route of ['/sales', '/analytics', '/products']) {
    await a.goto('/admin' + route)
    await measure(a, 'admin' + route.replace('/', '-'))
  }
  await actx.close()
  writeFileSync('test-results/mobile-overflow.json', JSON.stringify(results, null, 1))
  void API
})
