import { expect, test, type Locator, type Page } from '@playwright/test'
import { openAdmin, saveJson, tokens, watch, type Finding } from './support/qa'
import { API, amountRe, pageReady, settle } from '../tests/support/helpers'

/**
 * The state matrix: what a screen does when the data is empty, when the server fails, when a name is absurdly long, and
 * when a form is submitted with nothing in it.
 *
 * The empty state is reached by searching for something that cannot exist, not by faking a response body: a stub would
 * prove only that the page survives the shape this test imagined. The error state is forced with a real 500 on the
 * screen's own endpoint, which is the one thing a search cannot produce.
 *
 * Each case records a finding instead of inventing a copy string: the assertion is that the screen SAYS something, which
 * is the product's promise, not that it says a particular sentence.
 */

const SAYS = /لا توجد|لا يوجد|لا نتائج|فارغ|لم يتم العثور|غيّر البحث/
const COMPLAINS = /تعذر|فشل|خطأ|حاول|غير متاح|مشكلة/

type Case = { id: string; route: string; api: string; search?: { label: string; submit?: string } }

const CASES: Case[] = [
  { id: 'admin:products', route: '/admin/products', api: '**/api/products**', search: { label: 'بحث عن منتج' } },
  { id: 'admin:sales', route: '/admin/sales', api: '**/api/sales**', search: { label: 'بحث برقم الفاتورة', submit: 'بحث' } },
]

async function openRoute(page: Page, route: string): Promise<void> {
  await page.goto(route)
  await pageReady(page)
}

/** Polls the page's own text, so a screen that takes a moment to say "no results" is not called silent. */
async function says(page: Page, pattern: RegExp, timeout = 15_000): Promise<boolean> {
  const until = Date.now() + timeout
  while (Date.now() < until) {
    if (pattern.test(await page.locator('body').innerText())) return true
    await page.waitForTimeout(250)
  }
  return false
}

test('empty state: a search that matches nothing says so on the screens that offer a search', async ({ browser }) => {
  test.setTimeout(300_000)
  const { ctx, page } = await openAdmin(browser)
  const findings: Finding[] = []
  const results: unknown[] = []
  try {
    for (const c of CASES) {
      if (!c.search) continue
      await openRoute(page, c.route)
      const field = page.getByLabel(c.search.label).first()
      if ((await field.count()) === 0) {
        findings.push({ kind: 'no-search-control', screen: c.id, target: c.search.label, detail: 'the search field the inventory names is not on the screen' })
        continue
      }
      await field.fill(`zzz-لا-يوجد-شيء-بهذا-الاسم-${Date.now()}`)
      if (c.search.submit) {
        const submit = page.getByRole('button', { name: c.search.submit, exact: true }).first()
        if ((await submit.count()) > 0) await submit.click()
      }
      const saidEmpty = await says(page, SAYS)
      await page.screenshot({ path: `qa-artifacts/states/empty-${c.id.replace(/[^a-z0-9-]+/gi, '-')}.png`, fullPage: true })
      results.push({ screen: c.id, saidEmpty })
      if (!saidEmpty) {
        findings.push({ kind: 'no-empty-state', screen: c.id, target: 'search with no match', detail: 'the screen showed nothing that reads as "no results"' })
      }
    }
    saveJson('states-empty.json', { results, findings })
    expect(findings.filter((f) => f.kind === 'no-empty-state'), 'screens with no empty state').toEqual([])
  } finally {
    await ctx.close()
  }
})

test("error state: a 500 on the screen's own endpoint is shown to the user, in Arabic, instead of a blank page", async ({ browser }) => {
  test.setTimeout(300_000)
  const { ctx, page } = await openAdmin(browser)
  const findings: Finding[] = []
  const results: unknown[] = []
  const extra: Case = { id: 'admin:workers', route: '/admin/workers', api: '**/api/workers**' }
  try {
    for (const c of [...CASES, extra]) {
      await page.route(c.api, (route) => route.fulfill({ status: 500, contentType: 'application/json', body: '{"title":"qa forced failure"}' }))
      await openRoute(page, c.route)
      await settle(page)
      const body = await page.locator('body').innerText()
      const alert = await page.locator('[role="alert"]').count()
      const complains = COMPLAINS.test(body)
      const stuck = /جارٍ التحميل/.test(body)
      await page.screenshot({ path: `qa-artifacts/states/error-${c.id.replace(/[^a-z0-9-]+/gi, '-')}.png`, fullPage: true })
      await page.unroute(c.api)
      results.push({ screen: c.id, alert, complains, stuck })
      if (!alert && !complains) {
        findings.push({
          kind: 'silent-error',
          screen: c.id,
          target: c.api,
          detail: stuck ? 'the screen stayed on "جارٍ التحميل" after a 500' : 'a 500 produced no message the user can read',
        })
      }
    }
    saveJson('states-error.json', { results, findings })
    expect(findings, 'screens that fail silently when the server fails').toEqual([])
  } finally {
    await ctx.close()
  }
})

test('long text: a 180-character product name is shown whole and pushes nothing off the screen', async ({ browser, request }) => {
  test.setTimeout(240_000)
  const { admin } = await tokens(request)
  const stamp = Date.now().toString().slice(-6)
  const longName = `منتج-طويل-${stamp}-` + 'اسم طويل جدا '.repeat(9)
  const made = await request.post(`${API}/api/products`, {
    headers: admin,
    data: { name: longName, category: 'مشروبات', unit: 'قطعة', salePrice: 45, minStock: 0, trackStock: true },
  })
  expect(made.status(), `create the long-named product: ${await made.text()}`).toBeLessThan(300)

  const { ctx, page } = await openAdmin(browser)
  try {
    await page.setViewportSize({ width: 1366, height: 768 })
    await openRoute(page, '/admin/products')
    await page.getByLabel('بحث عن منتج').first().fill(String(stamp))
    await expect(page.getByText(longName.slice(0, 40), { exact: false }).first(), 'the long name is on the screen').toBeVisible({ timeout: 20_000 })
    const overflow = await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth)
    await page.screenshot({ path: 'qa-artifacts/states/long-name.png', fullPage: true })
    expect(overflow, 'a long name did not push the page sideways').toBeLessThanOrEqual(1)
  } finally {
    await ctx.close()
  }
})

/**
 * Validation: an empty submit must either be stopped before it leaves the browser or answered with a message. What it may
 * not do is reach the server silently and leave the user with no idea whether anything was saved.
 */
type FormCase = { id: string; route: string; form: string; endpoint: RegExp }

const FORMS: FormCase[] = [
  { id: 'admin:products', route: '/admin/products', form: 'إضافة منتج', endpoint: /^\/api\/products$/ },
  { id: 'admin:users-roles', route: '/admin/users-roles', form: 'إضافة موظف', endpoint: /^\/api\/users/ },
]

test('validation: submitting an empty form is refused or explained, never silently accepted', async ({ browser }) => {
  test.setTimeout(300_000)
  const { ctx, page } = await openAdmin(browser)
  const findings: Finding[] = []
  const results: unknown[] = []
  try {
    for (const f of FORMS) {
      await openRoute(page, f.route)
      // The button that reveals the form carries the same words as the form's own label.
      const opener = page.getByRole('button', { name: f.form }).first()
      if ((await opener.count()) === 0) {
        findings.push({ kind: 'no-form', screen: f.id, target: f.form, detail: 'the create form this suite knows is not on the screen' })
        continue
      }
      await opener.click()
      const form: Locator = page.locator(`form[aria-label="${f.form}"]`).first()
      if ((await form.count()) === 0) {
        findings.push({ kind: 'no-form', screen: f.id, target: f.form, detail: 'the button opened no form with this label' })
        continue
      }
      let posted = false
      const onRequest = (r: import('@playwright/test').Request) => {
        if (['POST', 'PUT', 'PATCH'].includes(r.method()) && f.endpoint.test(new URL(r.url()).pathname)) posted = true
      }
      page.on('request', onRequest)
      const first = form.locator('input, select, textarea').first()
      await first.press('Enter').catch(() => undefined)
      await page.waitForTimeout(900)
      page.off('request', onRequest)
      const explained = (await page.locator('[role="alert"]').count()) > 0
        || /مطلوب|اكتب|اختر|أدخل|لا يمكن|غير صالح|أكمل/.test(await page.locator('body').innerText())
      await page.screenshot({ path: `qa-artifacts/states/validation-${f.id.replace(/[^a-z0-9-]+/gi, '-')}.png`, fullPage: true })
      results.push({ screen: f.id, posted, explained })
      if (posted && !explained) {
        findings.push({ kind: 'silent-validation', screen: f.id, target: f.form, detail: 'an empty form reached the server and the user was told nothing' })
      }
      if (!posted && !explained) {
        findings.push({ kind: 'silent-refusal', screen: f.id, target: f.form, detail: 'an empty form was refused with no message on screen (native validation may have blocked it silently)' })
      }
    }
    saveJson('states-validation.json', { results, findings })
    expect(findings.filter((f) => f.kind === 'silent-validation'), 'empty submits that reached the server silently').toEqual([])
  } finally {
    await ctx.close()
  }
})

/** Loading: a slow server shows the app's own loading row, and never "no results" before the data arrives. */
test('loading state: a slow endpoint shows the loading row, not the empty message', async ({ browser }) => {
  test.setTimeout(180_000)
  const { ctx, page } = await openAdmin(browser)
  const api = '**/api/products**'
  try {
    await page.route(api, async (route) => {
      await new Promise((resolve) => setTimeout(resolve, 4000))
      await route.continue()
    })
    await page.goto('/admin/products', { waitUntil: 'commit' })
    const loading = page.locator('[data-testid="loading-skeleton"]')
    await expect(loading, 'the loading row is on screen while the products call is still open').toBeVisible({ timeout: 15_000 })
    const emptyWhileLoading = await page.locator('.admin-empty-state').isVisible().catch(() => false)
    await page.screenshot({ path: 'qa-artifacts/states/loading-products.png', fullPage: false })
    expect(emptyWhileLoading, 'the empty message did not appear while the data was still loading').toBe(false)
    await expect(loading, 'the loading row goes away when the data lands').toHaveCount(0, { timeout: 25_000 })
    await page.unroute(api)
  } finally {
    await ctx.close()
  }
})

/** Guards the shape the money comparisons in these checks rely on: a whole amount and a fraction both match. */
test("amount shapes used by these checks accept the app's real display", async () => {
  expect(amountRe(45).test('45 ج.م')).toBe(true)
  expect(amountRe(123.45).test('123.45 ج.م')).toBe(true)
  expect(amountRe(1000).test('1,000 ج.م')).toBe(true)
})
