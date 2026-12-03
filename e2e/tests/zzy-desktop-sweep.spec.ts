import { test, type Page } from '@playwright/test'
import { pw, settle } from './support/helpers'
import { writeFileSync } from 'node:fs'

// New spec (addition). Read-only, seeded data, real API + SQL Server. Venue PC sizes: 1366x768 and 1920x1080.
// It saves a viewport screenshot and a full-page screenshot per screen plus a sideways-overflow report; it does not assert layout.
const results: { size: string; page: string; viewport: number; scrollWidth: number; offenders: string[] }[] = []
const SIZES = [{ width: 1366, height: 768 }, { width: 1920, height: 1080 }]

async function shoot(page: Page, size: string, name: string) {
  await settle(page)
  await page.waitForTimeout(500)
  const r = await page.evaluate(() => {
    const vw = document.documentElement.clientWidth
    const bad: string[] = []
    document.querySelectorAll('body *').forEach((el) => {
      const b = el.getBoundingClientRect()
      if (b.width > 0 && (b.right > vw + 1 || b.left < -1) && bad.length < 8) bad.push(`${el.tagName.toLowerCase()}.${String((el as HTMLElement).className).slice(0, 40)}`)
    })
    return { vw, sw: document.documentElement.scrollWidth, bad }
  })
  results.push({ size, page: name, viewport: r.vw, scrollWidth: r.sw, offenders: r.bad })
  await page.screenshot({ path: `test-results/desk-${size}-${name}.png`, fullPage: false })
  await page.screenshot({ path: `test-results/desk-${size}-${name}-full.png`, fullPage: true })
}

for (const vp of SIZES) {
  const size = `${vp.width}x${vp.height}`
  test(`desktop ${size}: staff and admin screens`, async ({ browser }) => {
    test.setTimeout(480_000)
    const ctx = await browser.newContext({ viewport: vp })
    const page = await ctx.newPage()
    await page.goto('/')
    await page.getByPlaceholder('اسم المستخدم').fill('e2e_staff')
    await page.getByPlaceholder('كلمة المرور').fill(pw)
    await page.getByRole('button', { name: 'تسجيل الدخول' }).click()
    await page.getByText('E2E Staff').first().waitFor()
    await shoot(page, size, 'staff-home')
    const navNames: [string, RegExp][] = [['devices', /الأجهزة والجلسات/], ['pos', /الطلبات والمنتجات/], ['invoices', /الفواتير والمدفوعات/], ['shift', /شيفتي/], ['drinks', /مشروباتي/], ['activity', /سجل نشاطي/]]
    for (const [key, re] of navNames) {
      await page.getByRole('button', { name: re }).first().click({ timeout: 8000 })
      await page.waitForTimeout(400)
      await shoot(page, size, `staff-${key}`)
    }
    await ctx.close()

    const actx = await browser.newContext({ viewport: vp })
    const a = await actx.newPage()
    await a.goto('/admin/login')
    await a.getByPlaceholder('اسم المستخدم').fill('e2e_admin')
    await a.getByPlaceholder('كلمة المرور').fill(pw)
    await a.getByRole('button', { name: 'تسجيل الدخول' }).click()
    await a.waitForURL(/\/admin$/)
    await shoot(a, size, 'admin-overview')
    for (const route of ['/devices', '/sales', '/reports', '/analytics', '/products', '/shifts', '/collections', '/profit', '/expenses', '/debts', '/workers', '/employees', '/catalog', '/inventory', '/suppliers', '/sessions', '/special-prices', '/cash-reconciliation', '/attendance', '/tasks', '/users-roles', '/settings', '/audit-logs']) {
      await a.goto('/admin' + route)
      await shoot(a, size, 'admin' + route.replace('/', '-'))
    }
    await actx.close()
    writeFileSync(`test-results/desk-overflow-${size}.json`, JSON.stringify(results.filter((x) => x.size === size), null, 1))
  })
}
