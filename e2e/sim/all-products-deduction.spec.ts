import { expect, test, type Page } from '@playwright/test'
import * as fs from 'node:fs'
import * as path from 'node:path'

/**
 * Every product ordered on a real SQL Server through the real API, and the deduction checked line by line.
 *
 * Setup this spec performs on the throwaway database (nothing here is a product change; it is the state the venue
 * would be in before its first sale):
 *   1. prices every sellable product (a PendingPricing product cannot be sold at all),
 *   2. approves every draft recipe - the owner's rule (6 Dec 2026) is that a draft recipe deducts nothing, so without
 *      this step every sale would correctly deduct zero and the whole run would prove nothing,
 *   3. records an opening stock balance for every product a recipe draws from and every tracked product sold on its
 *      own, so no sale is refused for an empty shelf.
 * Then, for each of the 208 products in turn: one real checkout of quantity 1, the stock balance of every product read
 * before and after, and the delta compared with the recipe expanded to raw materials. The movement rows are read back
 * too, so the audit trail is checked and not just the balance.
 *
 * Pass/fail is per product. The spec fails at the end if any product differs, and prints the numbers.
 */

const API = 'http://localhost:5153'
const WEB = process.env.E2E_WEB_URL ?? 'http://localhost:3000'
const PW = process.env.E2E_PASSWORD ?? ''
const OUT = path.resolve('all-products-results')
const SHOTS = path.join(OUT, 'screens')

type Product = { id: string; name: string; category: string; unit: string; status: string; trackStock: boolean; isIngredient: boolean; stockQuantity: number; salePrice: number; avgCost: number }
type RecipeLine = { ingredientId: string; ingredientName: string; unit: string; quantity: number }
type Recipe = { productId: string; lines: RecipeLine[]; recipeStatus: string }
type Movement = { id: string; type: string; qtyDelta: number; balanceAfter: number; reason: string; createdAt: string }

type Row = {
  index: number; name: string; category: string; hasRecipe: boolean; trackStock: boolean; recipeStatus: string
  expected: { id: string; name: string; qty: number }[]
  actual: { id: string; name: string; delta: number }[]
  extra: { id: string; name: string; delta: number }[]
  movementProblems: string[]
  refused: string | null
  pass: boolean
  notes: string[]
}

test('every one of the 208 products: a real order deducts exactly its recipe, line by line', async ({ playwright, browser }) => {
  test.setTimeout(60 * 60_000)
  fs.mkdirSync(SHOTS, { recursive: true })
  const request = await playwright.request.newContext()
  const failures: string[] = []
  const setup: string[] = []

  const call = async (token: string, method: 'get' | 'post' | 'put', p: string, data?: unknown) => {
    const res = await request.fetch(API + p, { method, data, headers: { Authorization: `Bearer ${token}`, 'X-GHOST-Request': '1' } })
    let body: any = null
    try { body = await res.json() } catch { body = null }
    return { status: res.status(), body }
  }
  const login = async (u: string) => {
    const r = await request.post(`${API}/api/auth/login`, { data: { username: u, password: PW }, headers: { 'X-GHOST-Request': '1' } })
    const body: any = await r.json()
    if (!body?.accessToken) throw new Error(`login failed for ${u}: ${r.status()} ${JSON.stringify(body)}`)
    return body.accessToken as string
  }
  // includeIngredients: the products list hides ingredient rows unless asked (InventoryHandler.ListAsync), and every
  // deduction this spec checks is a movement on an ingredient. Without it the catalog has no ingredient balances at all:
  // the opening balance would read back as zero and every recipe line would look undeducted.
  const catalog = async (token: string): Promise<Product[]> => (await call(token, 'get', '/api/products?includeIngredients=true')).body as Product[]
  const stockMap = (list: Product[]) => new Map(list.map((p) => [p.id, Number(p.stockQuantity)]))
  const money = (n: number) => Math.round(n * 1000) / 1000

  const A = await login('e2e_admin')

  // ---------- business day and shift ----------
  const day = await call(A, 'post', '/api/business-days/ensure-open')
  if (day.status >= 300) throw new Error(`ensure-open failed: ${day.status} ${JSON.stringify(day.body)}`)
  const users = await call(A, 'get', '/api/users?pageSize=50')
  const me = (users.body.items as any[]).find((u) => u.userName === 'e2e_admin')
  if (!me) throw new Error('e2e_admin not found in /api/users')
  let shiftId: string | null = null
  const cur = await call(A, 'get', '/api/shifts/current')
  if (cur.status === 200 && cur.body?.id) shiftId = cur.body.id
  if (!shiftId) {
    const opened = await call(A, 'post', `/api/business-days/${day.body.businessDayId}/shifts`, { staffUserId: me.id, openingCash: 5000 })
    if (opened.status >= 300) throw new Error(`open shift failed: ${opened.status} ${JSON.stringify(opened.body)}`)
    const again = await call(A, 'get', '/api/shifts/current')
    shiftId = again.body?.id ?? null
  }
  if (!shiftId) throw new Error('no open shift after opening one')
  setup.push(`business day ${day.body.businessDayId}, shift ${shiftId} open`)

  // ---------- catalog ----------
  const all = await catalog(A)
  const sellable = all.filter((p) => !p.isIngredient)
  const byId = new Map(all.map((p) => [p.id, p]))
  if (sellable.length !== 208) failures.push(`catalog has ${sellable.length} sellable products, the seed ships 208`)
  setup.push(`catalog: ${all.length} rows, ${sellable.length} sellable, ${all.length - sellable.length} ingredients/packaging`)

  // ---------- price everything (a PendingPricing product cannot be sold) ----------
  let priced = 0
  for (const p of sellable) {
    if (p.status === 'Active' && p.salePrice > 0) continue
    const r = await call(A, 'put', `/api/products/${p.id}/price`, { price: 10, reason: 'all-products deduction run (CI scratch database)' })
    if (r.status >= 300) { failures.push(`price ${p.name}: ${r.status} ${JSON.stringify(r.body)}`); continue }
    priced++
  }
  setup.push(`priced ${priced} products at 10 EGP (the rest already had a price)`)

  // ---------- read every recipe, approve every draft ----------
  const recipes = new Map<string, Recipe>()
  for (const p of sellable) {
    const r = await call(A, 'get', `/api/products/${p.id}/recipe`)
    if (r.status !== 200) { recipes.set(p.id, { productId: p.id, lines: [], recipeStatus: 'None' }); continue }
    recipes.set(p.id, r.body as Recipe)
  }
  const withLines = [...recipes.values()].filter((r) => r.lines.length > 0)
  let approved = 0
  const approveFailures: string[] = []
  for (const r of withLines) {
    if (r.recipeStatus === 'Approved') continue
    const a = await call(A, 'post', `/api/products/${r.productId}/recipe/approve`)
    if (a.status >= 300) approveFailures.push(`${byId.get(r.productId)?.name}: ${a.status} ${JSON.stringify(a.body)}`)
    else approved++
  }
  setup.push(`recipes: ${withLines.length} products have lines, ${approved} approved by this run, ${withLines.filter((r) => r.recipeStatus === 'Approved').length} were already approved`)
  if (approveFailures.length) failures.push(...approveFailures.map((f) => `approve recipe ${f}`))

  // ---------- expand a recipe to raw materials (same rule as the sale: multiply, round once at the end) ----------
  const expand = (productId: string, qty: number, stack: string[] = []): Map<string, number> => {
    const leaves = new Map<string, number>()
    const r = recipes.get(productId)
    if (!r || r.lines.length === 0) { leaves.set(productId, qty); return leaves }
    if (stack.includes(productId)) throw new Error(`recipe cycle at ${byId.get(productId)?.name}`)
    if (stack.length >= 4) throw new Error(`recipe deeper than 4 at ${byId.get(productId)?.name}`)
    for (const line of r.lines) {
      for (const [id, v] of expand(line.ingredientId, Number(line.quantity) * qty, [...stack, productId])) leaves.set(id, (leaves.get(id) ?? 0) + v)
    }
    return leaves
  }
  const expectedFor = (p: Product) => {
    const r = recipes.get(p.id)
    if (!r || r.lines.length === 0) return new Map<string, number>(p.trackStock ? [[p.id, 1]] : [])
    const leaves = expand(p.id, 1)
    leaves.delete(p.id)
    return new Map([...leaves.entries()].map(([id, v]) => [id, Math.round(v * 1000) / 1000]))
  }

  // ---------- opening stock for everything a recipe draws from, and every tracked product sold on its own ----------
  const need = new Set<string>()
  for (const p of sellable) for (const id of expectedFor(p).keys()) need.add(id)
  const items = [...need].map((id) => {
    const p = byId.get(id)!
    const big = p.isIngredient ? 100000 : 10000
    return { productId: id, quantity: big, unitCost: 0.5 }
  })
  setup.push(`opening balance for ${items.length} products (${items.filter((i) => byId.get(i.productId)?.isIngredient).length} ingredients/packaging)`)
  for (let i = 0; i < items.length; i += 40) {
    const batch = items.slice(i, i + 40)
    const rec = await call(A, 'post', '/api/stock-receipts', {
      shiftId, isOpening: true, onCredit: false, invoiceReference: 'OPENING-all-products',
      notes: 'opening balance for the all-products deduction run', idempotencyKey: `allprod-open-${i}-${Date.now()}`,
      items: batch,
    })
    if (rec.status >= 300) throw new Error(`opening balance failed: ${rec.status} ${JSON.stringify(rec.body)}`)
    // Stock is applied when the receipt is created (StockReceipt.Receive); the status is Approved from the start.
    // Only a receipt left pending needs the admin's decision.
    if (String(rec.body?.status ?? '') !== 'Approved') {
      const ap = await call(A, 'post', `/api/stock-receipts/${rec.body.id}/approve`)
      if (ap.status >= 300) throw new Error(`opening balance approve failed: ${ap.status} ${JSON.stringify(ap.body)}`)
    }
  }
  // The balance really landed, checked rather than assumed: every product a recipe draws from must now be above zero.
  const afterIntake = stockMap(await catalog(A))
  const empty = items.filter((i) => (afterIntake.get(i.productId) ?? 0) <= 0)
  if (empty.length) throw new Error(`opening balance did not land for ${empty.length} products: ${empty.slice(0, 5).map((i) => byId.get(i.productId)?.name).join('، ')}`)

  // ---------- order every product, one real checkout each ----------
  const rows: Row[] = []
  const ordered = [...sellable].sort((a, b) => (a.category === b.category ? a.name.localeCompare(b.name, 'ar') : a.category.localeCompare(b.category, 'ar')))
  let before = stockMap(await catalog(A))
  for (let i = 0; i < ordered.length; i++) {
    const p = ordered[i]
    const expected = expectedFor(p)
    const row: Row = {
      index: i + 1, name: p.name, category: p.category, hasRecipe: (recipes.get(p.id)?.lines.length ?? 0) > 0,
      trackStock: p.trackStock, recipeStatus: recipes.get(p.id)?.recipeStatus ?? 'None',
      expected: [...expected.entries()].map(([id, qty]) => ({ id, name: byId.get(id)?.name ?? id, qty })),
      actual: [], extra: [], movementProblems: [], refused: null, pass: true, notes: [],
    }
    const sale = await call(A, 'post', '/api/sales/checkout', { shiftId, items: [{ productId: p.id, quantity: 1 }], idempotencyKey: `allprod-${i}-${p.id}` })
    if (sale.status >= 300) {
      row.refused = `${sale.status} ${sale.body?.error ?? JSON.stringify(sale.body)}`
      row.pass = false
      row.notes.push('the sale was refused')
      rows.push(row)
      continue
    }
    const after = stockMap(await catalog(A))
    const changed = new Map<string, number>()
    for (const [id, q] of after) {
      const was = before.get(id) ?? 0
      if (Math.abs(q - was) > 0.0005) changed.set(id, money(q - was))
    }
    for (const [id, delta] of changed) {
      if (expected.has(id)) row.actual.push({ id, name: byId.get(id)?.name ?? id, delta })
      else row.extra.push({ id, name: byId.get(id)?.name ?? id, delta })
    }
    for (const [id, qty] of expected) {
      const got = changed.get(id)
      if (got === undefined) { row.pass = false; row.notes.push(`${byId.get(id)?.name}: expected -${qty}, nothing left stock`) }
      else if (Math.abs(got + qty) > 0.0005) { row.pass = false; row.notes.push(`${byId.get(id)?.name}: expected -${qty}, actual ${got}`) }
      // the movement row itself, so the audit trail is checked and not only the balance
      const mv = await call(A, 'get', `/api/products/${id}/movements?take=3`)
      const rowsMv = (mv.body as Movement[]) ?? []
      const hit = rowsMv.find((m) => Math.abs(Number(m.qtyDelta) + qty) < 0.0005 && /RecipeConsumption|^Sale$/.test(m.type))
      if (!hit) row.movementProblems.push(`${byId.get(id)?.name}: no movement of -${qty} in the last three rows`)
      else if (Math.abs(Number(hit.balanceAfter) - (after.get(id) ?? 0)) > 0.0005) row.movementProblems.push(`${byId.get(id)?.name}: movement balanceAfter ${hit.balanceAfter} but the product reads ${after.get(id)}`)
    }
    for (const e of row.extra) { row.pass = false; row.notes.push(`unexpected deduction: ${e.name} ${e.delta}`) }
    if (row.movementProblems.length) { row.pass = false; row.notes.push(...row.movementProblems) }
    rows.push(row)
    before = after
    if ((i + 1) % 25 === 0) console.log(`  ... ${i + 1}/${ordered.length} products ordered`)
  }

  // ---------- report ----------
  const failed = rows.filter((r) => !r.pass)
  const withRecipe = rows.filter((r) => r.hasRecipe)
  const noRecipe = rows.filter((r) => !r.hasRecipe)
  const summary = {
    products: rows.length, withRecipe: withRecipe.length, noRecipe: noRecipe.length,
    passed: rows.length - failed.length, failed: failed.length,
    refused: rows.filter((r) => r.refused).length,
    setup, failures,
  }
  fs.writeFileSync(path.join(OUT, 'all-products-results.json'), JSON.stringify({ summary, rows }, null, 2), 'utf8')
  const csv = ['product,category,has_recipe,track_stock,recipe_status,expected,actual,pass,notes']
  for (const r of rows) {
    const q = (s: string) => `"${String(s).replace(/"/g, "'")}"`
    csv.push([q(r.name), q(r.category), r.hasRecipe ? 'yes' : 'no', r.trackStock ? 'yes' : 'no', r.recipeStatus,
      q(r.expected.map((e) => `${e.name} ${e.qty}`).join('; ')), q(r.actual.map((e) => `${e.name} ${e.delta}`).join('; ')),
      r.pass ? 'PASS' : 'FAIL', q([r.refused ?? '', ...r.notes].filter(Boolean).join(' | '))].join(','))
  }
  fs.writeFileSync(path.join(OUT, 'all-products-deduction.csv'), '\uFEFF' + csv.join('\n'), 'utf8')
  const md = ['# Every product ordered, deduction per line', '', `Products ordered: ${rows.length} (${withRecipe.length} with a recipe, ${noRecipe.length} sold as they are). Passed ${rows.length - failed.length}, failed ${failed.length}.`, '', '## Setup', ...setup.map((s) => `- ${s}`), '', '## Failures', ...(failed.length ? failed.map((f) => `- ${f.name}: ${[f.refused, ...f.notes].filter(Boolean).join(' | ')}`) : ['none']), '', '## Per product', '| # | product | category | recipe | expected | actual | result |', '| --- | --- | --- | --- | --- | --- | --- |', ...rows.map((r) => `| ${r.index} | ${r.name} | ${r.category} | ${r.hasRecipe ? 'yes' : 'no'} | ${r.expected.map((e) => `${e.name} ${e.qty}`).join('; ') || '-'} | ${r.actual.map((e) => `${e.name} ${e.delta}`).join('; ') || '-'} | ${r.pass ? 'PASS' : 'FAIL'} |`)]
  fs.writeFileSync(path.join(OUT, 'all-products-deduction.md'), md.join('\n'), 'utf8')
  console.log(md.slice(0, 12).join('\n'))

  // ---------- screenshots: the products that show each deduction shape ----------
  // Chosen because each one exercises a different path, so a reader sees the shape that failed if one does:
  //   كلاسيك موهيتو  - its recipe names another sold product (صودا ووتر), the nested case;
  //   قهوة تركي سادة - the smallest recipe, and one of the 19 hot drinks with no cup line;
  //   طاجن نوتيلا    - a dessert with five lines including its own packaging;
  //   اندومي         - a snack with box, lid and spoon, one of the two with no napkin line;
  //   بيبسي          - a ready product with no recipe, which deducts its own stock row.
  const shot = async (name: string, fn: (page: Page) => Promise<void>) => {
    const ctx = await browser.newContext({ viewport: { width: 1440, height: 900 } })
    const page = await ctx.newPage()
    try {
      await page.goto(`${WEB}/admin/login`)
      await page.getByPlaceholder('اسم المستخدم').fill('e2e_admin')
      await page.getByPlaceholder('كلمة المرور').fill(PW)
      await page.getByRole('button', { name: 'تسجيل الدخول' }).click()
      await page.waitForURL(/\/admin$/, { timeout: 30_000 })
      await fn(page)
      await page.screenshot({ path: path.join(SHOTS, `${name}.png`), fullPage: true })
      console.log(`  screenshot ${name}.png`)
    } catch (e) {
      console.log(`  screenshot ${name} failed: ${e instanceof Error ? e.message : String(e)}`)
    } finally { await ctx.close() }
  }
  const openDrawer = async (page: Page, productName: string, movements = false) => {
    await page.goto(`${WEB}/admin/products`)
    const row = page.locator('article.calm-device-row').filter({ has: page.getByText(productName, { exact: true }) }).first()
    await row.getByRole('button', { name: 'تفاصيل' }).click()
    await expect(page.getByTestId('product-recipe')).toBeVisible({ timeout: 20_000 })
    if (movements) { await page.getByRole('button', { name: 'حركات', exact: true }).click(); await page.waitForTimeout(1500) }
  }
  await shot('01-drink-nested-soda', (page) => openDrawer(page, 'كلاسيك موهيتو'))
  await shot('02-drink-smallest-recipe', (page) => openDrawer(page, 'قهوة تركي سادة'))
  await shot('03-dessert-five-lines', (page) => openDrawer(page, 'طاجن نوتيلا'))
  await shot('04-snack-packaging', (page) => openDrawer(page, 'اندومي'))
  await shot('05-ready-product-own-row', (page) => openDrawer(page, 'بيبسي', true))
  await shot('06-ingredient-movements', async (page) => {
    await page.goto(`${WEB}/admin/ingredients`)
    await page.waitForTimeout(2000)
    const row = page.locator('article.calm-device-row, tr').filter({ hasText: 'كوب كرتون وسط' }).first()
    if (await row.count()) await row.click().catch(() => undefined)
    await page.waitForTimeout(1500)
  })
  await shot('07-till', async (page) => {
    await page.goto(`${WEB}/`)
    await page.waitForTimeout(3000)
  })
  await shot('08-sales-list', async (page) => { await page.goto(`${WEB}/admin/sales`); await page.waitForTimeout(2500) })

  // ---------- verdict ----------
  console.log(`\n${rows.length - failed.length}/${rows.length} products passed.`)
  if (failed.length) console.log(failed.slice(0, 25).map((f) => `FAIL ${f.name}: ${[f.refused, ...f.notes].filter(Boolean).join(' | ')}`).join('\n'))
  expect(failed.map((f) => `${f.name}: ${[f.refused, ...f.notes].filter(Boolean).join(' | ')}`), 'products whose deduction did not match the recipe').toEqual([])
})
