import { expect, test } from '@playwright/test'
import { ADMIN_SCREENS } from './screens'
import { goStaff, openAdmin, openStaff, watch } from './support/qa'
import { pageReady, settle } from '../tests/support/helpers'

/**
 * Roles, from the screen's side. The API side is already covered (zz11-staff-money-access): a staff token gets 403 on
 * every money and report endpoint. What was never checked is the other half: a control the admin alone may use must not
 * be on the staff screen at all, because a control a staff member can see but not use is worse than one that is absent.
 *
 * The rule the owner set for this ("Do not assume that every discovered control is available to every user role") is the
 * one enforced here.
 */

test('staff: no admin-only control is on the staff screens', async ({ browser }) => {
  test.setTimeout(300_000)
  const { ctx, page } = await openStaff(browser)
  const problems = watch(page)
  try {
    // 1. The POS discount. staff-pos.tsx labels it "الخصم (أدمن فقط)" for an admin and plain "الخصم" for staff.
    expect(await goStaff(page, 'الطلبات والمنتجات'), 'the products section is reachable').toBe(true)
    await settle(page)
    const discountLabels = await page.locator('label').evaluateAll((labels) =>
      labels.map((l) => (l.textContent ?? '').replace(/\s+/g, ' ').trim()).filter((t) => t.startsWith('الخصم')),
    )
    for (const label of discountLabels) {
      expect(label, 'the staff discount label must not be the admin-only wording').not.toContain('أدمن')
    }

    // 2. The intake payment method. "رصيد افتتاحي" is an admin option (staff-intake.tsx renders it only for isAdmin).
    expect(await goStaff(page, 'توريد المخزون'), 'the intake section is reachable').toBe(true)
    await settle(page)
    const method = page.locator('select[aria-label="طريقة الدفع"]').first()
    if ((await method.count()) > 0) {
      expect(await method.locator('option[value="opening"]').count(), 'staff are not offered the opening-balance payment method').toBe(0)
      expect(await method.locator('option[value="treasury"]').count(), 'staff are not offered the treasury payment method').toBe(0)
    }

    // 3. The invoices panel: staff see their own invoices and not the admin's total.
    expect(await goStaff(page, 'الفواتير والمدفوعات'), 'the payments section is reachable').toBe(true)
    await settle(page)
    const body = await page.locator('body').innerText()
    expect(body, 'the staff invoices panel says whose invoices these are').toContain('فواتيرك')
    expect(body, 'the staff invoices panel does not claim to show every invoice').not.toContain('كل الفواتير')

    // 4. No way into the admin area from the staff shell.
    expect(await page.locator('a[href^="/admin"]').count(), 'the staff shell has no link into the admin area').toBe(0)
    expect(problems, 'no script error or failing request while walking the staff screens').toEqual([])
  } finally {
    await ctx.close()
  }
})

test('admin: every sidebar link opens a real screen, and the not-found screen exists for a route that is not one', async ({ browser }) => {
  test.setTimeout(600_000)
  const { ctx, page } = await openAdmin(browser)
  try {
    // The sidebar's groups start collapsed, so their links are not in the DOM until the group is opened.
    for (const head of await page.locator('.admin-nav-group-head').all()) {
      if ((await head.getAttribute('aria-expanded')) !== 'true') await head.click()
    }
    const hrefs = [...new Set(await page.locator('.admin-nav a[href^="/admin"]').evaluateAll((links) => links.map((a) => a.getAttribute('href') ?? '')))]
    expect(hrefs.length, 'the sidebar offers its links').toBeGreaterThanOrEqual(ADMIN_SCREENS.length - 1)
    const dead: string[] = []
    for (const href of hrefs) {
      await page.goto(href)
      await pageReady(page)
      const body = await page.locator('body').innerText()
      // The shell renders a named fallback for a section it does not know. A link that lands on it is a broken link.
      if (body.includes('الصفحة غير موجودة')) dead.push(href)
      if (!/^\/admin(\/[a-z-]+)?$/.test(href)) dead.push(`${href} (not a known admin shape)`)
    }
    expect(dead, 'admin sidebar links that do not open a screen').toEqual([])

    // And the fallback itself must exist, so a link to a missing screen cannot silently look like a working one.
    await page.goto('/admin/qa-route-that-does-not-exist')
    await pageReady(page)
    expect(await page.locator('body').innerText(), 'an unknown admin route says the page does not exist').toContain('الصفحة غير موجودة')
  } finally {
    await ctx.close()
  }
})

test('admin: the role label under the account name is Arabic, never the raw role name', async ({ browser }) => {
  const { ctx, page } = await openAdmin(browser)
  try {
    const account = page.locator('.admin-account')
    await expect(account, 'the sidebar shows the signed-in account').toBeVisible()
    // The role is its own element under the name. The name itself is free text ("E2E Admin" is a person's name, not a
    // role), so only the role line is checked for the raw English role name.
    const role = (await account.locator('small').innerText()).replace(/\s+/g, ' ')
    expect(role, 'the account block names the role in Arabic').toMatch(/مدير|موظف|كاشير/)
    expect(role, 'the role line does not print the raw role name').not.toMatch(/\b(Admin|Staff|Cashier)\b/)
  } finally {
    await ctx.close()
  }
})
