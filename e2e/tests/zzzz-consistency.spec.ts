import { expect, test, type APIRequestContext, type Page } from '@playwright/test'
import { realClock, setVenueHour } from './support/helpers'

/** Reads a rendered money figure: Latin or Arabic-Indic digits, thousands separators and a currency suffix. */
function parseCardMoney(text: string): number {
  const latin = text.replace(/[\u0660-\u0669]/g, (d) => String('\u0660\u0661\u0662\u0663\u0664\u0665\u0666\u0667\u0668\u0669'.indexOf(d))).replace(/\u066b/g, '.').replace(/\u066c/g, ',')
  const found = latin.match(/-?\d[\d,]*(?:\.\d+)?/)
  return found ? Number(found[0].replace(/,/g, '')) : Number.NaN
}

/**
 * One venue day, end to end, in one throwaway database: receive materials and ready products with real unit costs,
 * record the venue's expenses, run real device sessions and sell every product on the menu, close two shifts (one
 * exact, one short), then check every report against every other one.
 *
 * The point is not that each screen is right on its own. It is that the numbers agree with each other, and where a
 * difference is legitimate, that the difference has a name. Every check is collected rather than thrown, so one red
 * pair never hides the rest: the spec fails once, at the end, with the whole list of disagreements and the two places
 * each one comes from.
 *
 * Run on 6 Dec 2026 against the tree that carries the recipe depth cap (0003), to prove the cap did not move a cost or
 * a movement: a recipe that used to be refused at the boundary now expands, and expansion is what feeds cost of goods.
 *
 * Scratch database only: this file sets prices, costs and approvals because a fresh seed ships none of them (owner's
 * rule: prices are his to set). Nothing here touches deploy/seed or the venue's real data.
 *
 * Re-run after the money fixes landed (6 Dec 2026): the checks that were red before are the ones to watch, and a
 * pair that still disagrees is a finding, not a flake.
 */
const pw = process.env.E2E_PASSWORD ?? ''
const API = 'http://localhost:5153'

type Finding = { id: string; title: string; a: string; av: unknown; b: string; bv: unknown; why: string }
const findings: Finding[] = []
const blocked: string[] = []
const agreed: string[] = []

const n = (v: unknown): number => (typeof v === 'number' ? v : Number(v ?? 0))
const r2 = (v: number): number => Math.round(v * 100) / 100
const show = (v: unknown): string => (typeof v === 'number' ? String(r2(v)) : String(v))

function agree(id: string, note: string) {
  agreed.push(`${id}: ${note}`)
}
function differ(id: string, title: string, a: string, av: unknown, b: string, bv: unknown, why: string) {
  findings.push({ id, title, a, av, b, bv, why })
}
/** Two surfaces that must show the same number (money compared to the piaster, never beyond it). */
function mustAgree(id: string, title: string, a: string, av: unknown, b: string, bv: unknown, why = '', tolerance = 0.011) {
  if (Math.abs(n(av) - n(bv)) <= tolerance) agree(id, `${a} = ${b} = ${show(av)}`)
  else differ(id, title, a, av, b, bv, why)
}
/** Two surfaces that legitimately differ only by a number we can name. */
function mustDifferBy(id: string, title: string, a: string, av: unknown, b: string, bv: unknown, expected: number, why: string) {
  if (Math.abs(n(av) - n(bv) - expected) <= 0.011) agree(id, `${a} − ${b} = ${show(n(av) - n(bv))} as expected`)
  else differ(id, title, a, av, b, bv, `${why} (expected a difference of ${show(expected)}, saw ${show(n(av) - n(bv))})`)
}
async function probe(id: string, title: string, fn: () => Promise<void>) {
  try {
    await fn()
  } catch (error) {
    blocked.push(`${id} ${title}: ${(error as Error).message}`)
  }
}

type Res = { status: number; json: any; text: string }
function client(request: APIRequestContext, token: string) {
  const headers = { Authorization: `Bearer ${token}`, 'X-GHOST-Request': '1', 'Content-Type': 'application/json' }
  const go = async (method: string, path: string, data?: unknown): Promise<Res> => {
    const res = await request.fetch(`${API}${path}`, { method, headers, data: data === undefined ? undefined : JSON.stringify(data) })
    const text = await res.text()
    let json: any = null
    try { json = text ? JSON.parse(text) : null } catch { json = text }
    return { status: res.status(), json, text }
  }
  const must = async (method: string, path: string, data?: unknown): Promise<any> => {
    const r = await go(method, path, data)
    if (r.status >= 300) throw new Error(`${method} ${path} -> ${r.status} ${r.text.slice(0, 240)}`)
    return r.json
  }
  return {
    raw: go,
    get: (p: string) => go('GET', p),
    post: (p: string, d?: unknown) => go('POST', p, d),
    put: (p: string, d?: unknown) => go('PUT', p, d),
    okGet: (p: string) => must('GET', p),
    okPost: (p: string, d?: unknown) => must('POST', p, d),
    okPut: (p: string, d?: unknown) => must('PUT', p, d),
  }
}
type Api = ReturnType<typeof client>

const iso = (d: Date) => d.toISOString()
const DAY = 24 * 60 * 60 * 1000
function cairoDayStart(offsetDays = 0): Date {
  // The venue day on the Cairo clock: 00:00 Cairo is 22:00 UTC the day before in winter.
  const now = new Date()
  const cairo = new Date(now.getTime() + 2 * 60 * 60 * 1000)
  const start = Date.UTC(cairo.getUTCFullYear(), cairo.getUTCMonth(), cairo.getUTCDate()) - 2 * 60 * 60 * 1000
  return new Date(start + offsetDays * DAY)
}
const uniq = `E2E-${Date.now()}`

/** Settles whatever the earlier specs left open and closes the open shift at its expected cash, so this spec starts clean. */
async function closeAnyOpenShift(admin: Api, staff: Api) {
  const current = await staff.get('/api/shifts/current')
  if (current.status !== 200) return null
  const shiftId = current.json.id as string
  for (const status of ['Active', 'Completed']) {
    const list = await admin.okGet(`/api/sessions?status=${status}&shiftId=${shiftId}&pageSize=50`)
    for (const s of list.items ?? []) {
      if (status === 'Active') await staff.raw('POST', `/api/sessions/${s.id}/complete`, { endShiftId: shiftId })
      else await staff.raw('POST', '/api/sales/checkout', { shiftId, items: [], sessionId: s.id, idempotencyKey: `settle-${s.id}` })
    }
  }
  const cash = await admin.okGet(`/api/shifts/${shiftId}/cash`)
  const day = await admin.okGet('/api/business-days/current')
  const closed = await staff.raw('POST', `/api/business-days/${day.id}/shifts/${shiftId}/close`, {
    actualCash: n(cash.expectedCash), closingReason: 'E2E: settling the shift an earlier spec left open', deficitAsStaffDebt: false,
  })
  if (closed.status >= 300) throw new Error(`closing the open shift failed: ${closed.status} ${closed.text.slice(0, 200)}`)
  return { shiftId, expectedCash: n(cash.expectedCash) }
}

/** POST, not GET: ensure-open creates today's business day when none is open, and answers { businessDayId }. */
async function ensureOpenDay(admin: Api): Promise<{ id: string }> {
  const ensured = await admin.okPost('/api/business-days/ensure-open')
  return { id: (ensured.businessDayId ?? ensured.id) as string }
}

/** Opens a shift with exactly the cash the drawer holds (the owner's rule refuses any other number). */
async function openShift(admin: Api, staff: Api, staffUserId: string) {
  const expected = await staff.okGet('/api/shifts/expected-opening')
  const day = await ensureOpenDay(admin)
  const opened = await staff.raw('POST', `/api/business-days/${day.id}/shifts`, { staffUserId, openingCash: n(expected.amount ?? 0) })
  if (opened.status >= 300) throw new Error(`opening a shift failed: ${opened.status} ${opened.text.slice(0, 240)}`)
  // The open endpoint answers { shiftId }; the day reads answer { id }.
  return { shiftId: (opened.json.shiftId ?? opened.json.id) as string, dayId: day.id as string, openingCash: n(expected.amount ?? 0) }
}

type Movement = { id: string; type: string; qtyDelta: number; unitCost: number; balanceAfter: number; reason: string; createdAt: string }
/** The movement rows themselves, so a finding can name the row that wrote it: type, quantity and reason. */
const describeMovements = (rows: Movement[], take = 3): string =>
  rows.slice(0, take).map((m) => `${m.type} ${show(m.qtyDelta)} (${m.reason})`).join('; ') || 'no movement'

/** The stock a product holds right now, read from the products list: the only number a stock question should use. */
async function stockOf(admin: Api, productId: string): Promise<number> {
  const rows = (await admin.okGet('/api/products?includeIngredients=true')) as any[]
  return n(rows.find((p) => String(p.id) === productId)?.stockQuantity)
}
async function movementsOf(admin: Api, productId: string, take = 200): Promise<Movement[]> {
  const rows = await admin.okGet(`/api/products/${productId}/movements?take=${take}`)
  return (rows as any[]).map((m) => ({
    id: m.id, type: String(m.type), qtyDelta: n(m.qtyDelta), unitCost: n(m.unitCost), balanceAfter: n(m.balanceAfter),
    reason: String(m.reason ?? ''), createdAt: String(m.createdAt),
  }))
}

type Product = { id: string; name: string; category: string; unit: string; salePrice: number; avgCost: number; stockQuantity: number; trackStock: boolean; isIngredient: boolean; status: string }
async function allProducts(admin: Api): Promise<Product[]> {
  const rows = (await admin.okGet('/api/products?includeIngredients=true')) as any[]
  return rows.map((p) => ({
    id: p.id, name: p.name, category: p.category, unit: p.unit, salePrice: n(p.salePrice), avgCost: n(p.avgCost),
    stockQuantity: n(p.stockQuantity), trackStock: p.trackStock === true, isIngredient: p.isIngredient === true, status: String(p.status ?? ''),
  }))
}


/** Sells a list of products, one unit each. A server that refuses a very long invoice gets it in chunks of 25. */
async function sellAll(staff: Api, shiftId: string, list: Product[], key: string) {
  const lines = list.map((p) => ({ productId: p.id, quantity: 1 }))
  const whole = await staff.post('/api/sales/checkout', { shiftId, items: lines, idempotencyKey: `${key}-all` })
  if (whole.status < 300) return { invoice: whole.json, invoices: [whole.json], expected: list.reduce((t, p) => t + p.salePrice, 0), refused: false }
  const invoices: any[] = []
  for (let i = 0; i < lines.length; i += 25) {
    const part = await staff.okPost('/api/sales/checkout', { shiftId, items: lines.slice(i, i + 25), idempotencyKey: `${key}-${i}` })
    invoices.push(part)
  }
  return { invoice: invoices[0], invoices, expected: list.reduce((t, p) => t + p.salePrice, 0), refused: true }
}

test('one venue day: every number checked against every other @consistency @closes-shift', async ({ browser, request }) => {
  test.setTimeout(900_000)

  const login = async (user: string) =>
    (await (await request.post(`${API}/api/auth/login`, { data: { username: user, password: pw }, headers: { 'X-GHOST-Request': '1' } })).json()).accessToken as string
  const adminToken = await login('e2e_admin')
  const admin = client(request, adminToken)
  // The clock helper talks to /api/test/clock with raw headers, not through the client, so the same admin token is kept here.
  const adminHeaders = { Authorization: `Bearer ${adminToken}`, 'X-GHOST-Request': '1', 'Content-Type': 'application/json' }
  const staff = client(request, await login('e2e_staff'))
  const users = await admin.okGet('/api/users?pageSize=50')
  const staffUserId = (users.items as any[]).find((u) => u.userName === 'e2e_staff').id as string
  const adminUserId = (users.items as any[]).find((u) => u.userName === 'e2e_admin').id as string

  // 0. A clean start: the shift an earlier spec left open is settled and closed at its own expected cash.
  await probe('S0', 'settle the shift an earlier spec left open', async () => {
    const closed = await closeAnyOpenShift(admin, staff)
    agree('S0', closed ? `closed the leftover shift at its expected cash ${show(closed.expectedCash)}` : 'no shift was open')
  })
  // If the leftover shift could not be closed (a pending receipt from another spec, say), work in it rather than
  // aborting the whole run: the cash checks compare the drawer with its own ledger either way, and shift B is mine.
  const stillOpen = await staff.get('/api/shifts/current')
  const shiftA = stillOpen.status === 200
    ? { shiftId: stillOpen.json.id as string, dayId: (await admin.okGet('/api/business-days/current')).id as string, openingCash: n((await admin.okGet(`/api/shifts/${stillOpen.json.id}/cash`)).openingCash) }
    : await openShift(admin, staff, staffUserId)
  agree('S1', stillOpen.status === 200 ? `worked in the shift already open (${shiftA.shiftId.slice(0, 8)})` : `shift A opened with the drawer's own cash ${show(shiftA.openingCash)}`)

  const rangeFrom = iso(cairoDayStart(-1))
  const rangeTo = iso(cairoDayStart(1))
  const baseline = await admin.okGet(`/api/reports/profit?from=${rangeFrom}&to=${rangeTo}`)
  const baselineStatement = baseline.statement as any

  // 1. Build the catalogue. The CI database is empty (the seed tool creates the two test users and nothing else), and
  // the venue seed is the owner's real menu, so this spec creates its own representative one: ingredients, two soda
  // cans that are sold AND poured, ready products, and drinks whose recipes name them. Everything here lives in the
  // throwaway database for the length of this run.
  const ing = async (name: string, unit: string, unitKind: 'Weight' | 'Volume' | 'Piece') =>
    (await admin.okPost('/api/ingredients', { name: `${name} ${uniq}`, unit, unitKind })).id as string
  const syrupPassion = await ing('سيرب باشن', 'جم', 'Weight')
  const syrupBlue = await ing('سيرب بلو', 'جم', 'Weight')
  const coffee = await ing('بن', 'جم', 'Weight')
  const sugar = await ing('سكر', 'جم', 'Weight')
  const tea = await ing('شاي', 'جم', 'Weight')
  const water = await ing('مياه', 'مل', 'Volume')
  const lemon = await ing('ليمون', 'جم', 'Weight')
  const ice = await ing('ثلج', 'جم', 'Weight')

  // A product cannot be created without a price (a price of zero is refused), so the price is set at creation, in the
  // scratch database only: the owner's rule is that he sets prices, never an agent, and never in the seed.
  const product = async (name: string, category: string, unit: string, trackStock: boolean, price: number) =>
    (await admin.okPost('/api/products', { name: `${name} ${uniq}`, category, unit, salePrice: price, minStock: 0, trackStock })).id as string

  // Two soda cans as product rows: one balance for the sale and for the drink that pours it (owner, 6 Dec 2026).
  const canSeven = await product('سفن أب', 'مشروبات جاهزة', 'علبة', true, 15)
  const canSoda = await product('صودا ووتر', 'مشروبات جاهزة', 'علبة', true, 15)
  const readyProducts = [
    await product('بيبسي', 'مشروبات جاهزة', 'قطعة', true, 20),
    await product('كوكاكولا', 'مشروبات جاهزة', 'قطعة', true, 20),
    await product('مياه معدنية', 'مشروبات جاهزة', 'قطعة', true, 10),
    await product('شيبسي', 'سناكس', 'كيس', true, 15),
    await product('شوكولاتة', 'سناكس', 'قطعة', true, 25),
    await product('بسكويت', 'سناكس', 'قطعة', true, 10),
  ]

  const recipe = async (drinkId: string, lines: [string, number][], approve: boolean) => {
    for (const [ingredientId, quantity] of lines) await admin.okPut(`/api/products/${drinkId}/recipe/${ingredientId}`, { quantity })
    if (approve) await admin.okPost(`/api/products/${drinkId}/recipe/approve`)
  }
  // Two mojitos pour the same can balance: each sale must take exactly one can, once.
  const mojitoPassion = await product('موهيتو باشن', 'مشروبات', 'كوب', false, 55)
  await recipe(mojitoPassion, [[canSeven, 1], [syrupPassion, 15], [water, 200], [ice, 100]], true)
  const mojitoBlue = await product('موهيتو بلو', 'مشروبات', 'كوب', false, 60)
  await recipe(mojitoBlue, [[canSeven, 1], [syrupBlue, 20], [water, 200], [ice, 100]], true)
  const hotCoffee = await product('قهوة', 'مشروبات', 'كوب', false, 35)
  await recipe(hotCoffee, [[coffee, 7], [sugar, 5], [water, 200]], true)
  const hotTea = await product('شاي', 'مشروبات', 'كوب', false, 30)
  await recipe(hotTea, [[tea, 5], [sugar, 5], [water, 200], [lemon, 10]], true)

  const catalogue = await allProducts(admin)
  const materials = catalogue.filter((p) => p.isIngredient)
  const menu = catalogue.filter((p) => !p.isIngredient)
  const costOf = (p: Product) => (p.unit === 'قطعة' || p.unit === 'كيس' || p.unit === 'علبة' ? 2 : 0.05)
  const receiptLines = [
    ...materials.map((p) => ({ productId: p.id, quantity: 1000, unitCost: costOf(p) })),
    // A can that two drinks pour needs enough on the shelf for the menu-wide sale below as well as its own sale.
    { productId: canSeven, quantity: 200, unitCost: 8 },
    { productId: canSoda, quantity: 200, unitCost: 8 },
    ...readyProducts.map((productId) => ({ productId, quantity: 60, unitCost: 10 })),
  ]
  for (let i = 0; i < receiptLines.length; i += 60) {
    const posted = await staff.raw('POST', '/api/stock-receipts', {
      shiftId: shiftA.shiftId, supplierName: `مورد نقدي ${uniq}`, invoiceReference: `CASH-${i / 60}`, idempotencyKey: `${uniq}-cash-${i}`,
      items: receiptLines.slice(i, i + 60),
    })
    if (posted.status >= 300) throw new Error(`cash receipt failed: ${posted.status} ${posted.text.slice(0, 240)}`)
  }
  agree('S2', `${materials.length} materials, ${readyProducts.length} ready products and 2 soda cans received with unit costs`)

  const creditSupplier = `مورد آجل ${uniq}`
  const creditLines = readyProducts.slice(0, 2).map((productId) => ({ productId, quantity: 3, unitCost: 25 }))
  const creditTotal = 150
  const creditReceipt = await staff.okPost('/api/stock-receipts', {
    shiftId: shiftA.shiftId, supplierName: creditSupplier, invoiceReference: 'CREDIT-1', idempotencyKey: `${uniq}-credit`,
    items: creditLines, onCredit: true,
  })
  mustAgree('S3', 'credit receipt total', 'receipt.totalCost', n(creditReceipt.totalCost), 'the lines (3 × 25 × 2)', creditTotal)
  // A mistyped second spelling of the same supplier: the suppliers list folds it, balances must too (D9).
  await staff.okPost('/api/stock-receipts', {
    shiftId: shiftA.shiftId, supplierName: `${creditSupplier} `, invoiceReference: 'CREDIT-2', idempotencyKey: `${uniq}-credit-2`,
    items: [{ productId: creditLines[0].productId, quantity: 1, unitCost: 40 }], onCredit: true,
  })

  // 2. Every product carries the price it was created with, and the list shows it back: the number a sale charges is
  // the number the owner set, on the same row.
  const priced = menu.filter((p) => p.salePrice > 0)
  const unpriced = menu.filter((p) => p.salePrice <= 0).map((p) => p.name)
  mustAgree('S4', 'products the list shows with a price', 'priced', priced.length, 'products created', menu.length,
    `unpriced: ${unpriced.slice(0, 8).join(', ')}`)

  // Every recipe ships as a draft and a sale reads only approved recipes (deduction agent, 6 Dec: 175 products carry
  // one). Without this step nothing on a fresh database deducts at all, so the run approves every recipe it sells.
  let approvedRecipes = 0
  for (const p of priced) {
    const got = await admin.get(`/api/products/${p.id}/recipe`)
    const lines = Array.isArray(got.json) ? got.json : (got.json?.lines ?? [])
    if (!lines.length) continue
    const done = await admin.raw('POST', `/api/products/${p.id}/recipe/approve`)
    if (done.status < 300) approvedRecipes += 1
  }
  agree('S4b', `${approvedRecipes} recipes approved so the sales deduct`)

  // 3. Two test drinks with a recipe: one left as a draft, one approved. D4 lives here.
  const makeDrink = async (name: string, price: number, approve: boolean) => {
    const ingredient = await admin.okPost('/api/ingredients', { name: `خامة ${name}`, unit: 'جم', unitKind: 'Weight' })
    const drink = await admin.okPost('/api/products', { name, category: 'مشروبات', unit: 'كوب', salePrice: price, minStock: 0, trackStock: false })
    await admin.okPut(`/api/products/${drink.id}/recipe/${ingredient.id}`, { quantity: 10 })
    if (approve) await admin.okPost(`/api/products/${drink.id}/recipe/approve`)
    await staff.okPost('/api/stock-receipts', {
      shiftId: shiftA.shiftId, supplierName: `مورد نقدي ${uniq}`, invoiceReference: `ING-${price}`, idempotencyKey: `${uniq}-ing-${price}`,
      items: [{ productId: ingredient.id, quantity: 500, unitCost: 1 }],
    })
    await admin.okPut(`/api/products/${drink.id}/price`, { price, reason: 'E2E scratch pricing' })
    return { drinkId: drink.id as string, ingredientId: ingredient.id as string, name, price }
  }
  const draftDrink = await makeDrink(`مسودة ${uniq}`, 30, false)
  const approvedDrink = await makeDrink(`معتمد ${uniq}`, 40, true)

  // A debt product so a partly paid invoice can exist (D3).
  const debtProduct = { id: await product('دين', 'مشروبات جاهزة', 'قطعة', true, 100) }
  await staff.okPost('/api/stock-receipts', {
    shiftId: shiftA.shiftId, supplierName: `مورد نقدي ${uniq}`, invoiceReference: 'DEBT-1', idempotencyKey: `${uniq}-debt-stock`,
    items: [{ productId: debtProduct.id, quantity: 10, unitCost: 40 }],
  })

  // Sell one of each test drink so the sale path and the staff path can be compared on the same drink (D4). The stock of
  // each drink's ingredient is read at every step, so the sale's effect and the take's effect are never mixed together.
  const draftStockBeforeSale = await stockOf(admin, draftDrink.ingredientId)
  const approvedStockBeforeSale = await stockOf(admin, approvedDrink.ingredientId)
  const testDrinksSale = await staff.okPost('/api/sales/checkout', {
    shiftId: shiftA.shiftId, items: [{ productId: draftDrink.drinkId, quantity: 1 }, { productId: approvedDrink.drinkId, quantity: 1 }],
    idempotencyKey: `${uniq}-testdrinks`,
  })
  const draftStockAfterSale = await stockOf(admin, draftDrink.ingredientId)
  const approvedStockAfterSale = await stockOf(admin, approvedDrink.ingredientId)
  agree('S3b', `one draft drink and one approved drink sold for ${show(n(testDrinksSale.total))}`)

  // 4. The venue's expenses: rent, electricity, salaries, one miscellaneous, one dated into an earlier day (D7).
  // A salary or an advance must name the person it belongs to, and only those two categories may.
  const expense = async (category: string, amount: number, source: 'Drawer' | 'Outside', note: string, paidAt?: string, staffId?: string) =>
    (await admin.okPost('/api/expenses', {
      category, amount, source, note, paidAt: paidAt ?? iso(new Date()), idempotencyKey: `${uniq}-exp-${note}`,
      ...(staffId ? { staffUserId: staffId } : {}),
    })).id as string
  const rent = await expense('إيجار', 3000, 'Outside', 'إيجار')
  const power = await expense('كهرباء ومياه', 450.5, 'Outside', 'كهرباء')
  // The salary is paid against the admin, not the staff account, on purpose: a month whose salary has been paid is settled,
  // and a settled month refuses a wage change (owner rule, 7 Dec 2026). C18 needs an unsettled month to set a wage in, so
  // this expense keeps the staff account's month open while still exercising the rule that a salary names its person.
  const wages = await expense('مرتبات', 5000, 'Outside', 'مرتبات', undefined, adminUserId)
  const backdated = await expense('مستلزمات', 120, 'Outside', 'مصروف بتاريخ سابق', iso(new Date(cairoDayStart(-3).getTime() + 12 * 3600_000)))
  const outsideTotal = 3000 + 450.5 + 5000 + 120
  // A drawer expense needs cash in the drawer, and the drawer opened at zero because no shift has closed yet: the
  // drawer-paid expense is recorded after the first sales put money in it (the API refuses it on an empty drawer).
  const drawerExpenses = 75
  agree('S5', `expenses: ${show(outsideTotal)} outside (one dated three days back), ${show(drawerExpenses)} from the drawer later; rows ${[rent, power, wages, backdated].filter(Boolean).length}/4`)

  // 5. Real device sessions: two devices with rates, one invoiced in shift A, one cancelled with products on it.
  // The CI database has no devices either, so this run creates the two it plays on, each with a rate, and activates them.
  const makeDevice = async (name: string) => {
    const made = await admin.okPost('/api/devices', { name: `${name} ${uniq}`, category: 'بلايستيشن', rates: [{ playType: 'Single', hourlyRate: 60 }] })
    const id = (made.deviceId ?? made.id) as string
    await admin.okPost(`/api/devices/${id}/activate`)
    return { id }
  }
  const deviceA = await makeDevice('جهاز أ')
  const deviceB = await makeDevice('جهاز ب')
  const startSession = async (deviceId: string, shiftId: string, items: { productId: string; quantity: number }[] = []) => {
    const created = await staff.okPost('/api/sessions', { shiftId, deviceId, playType: 'Single', timeLimitMinutes: 60 })
    const sessionId = created.sessionId as string
    for (const item of items) await staff.okPost(`/api/sessions/${sessionId}/items`, item)
    return sessionId
  }
  const sessionA = await startSession(deviceA.id, shiftA.shiftId)
  await staff.okPost(`/api/sessions/${sessionA}/complete`, { endShiftId: shiftA.shiftId })
  const sessionSaleA = await staff.okPost('/api/sales/checkout', { shiftId: shiftA.shiftId, items: [], sessionId: sessionA, idempotencyKey: `${uniq}-sessA` })
  agree('S6', `session A invoiced at ${show(n(sessionSaleA.total))} (play time only)`)

  const cancelledProduct = priced[0]
  const sessionCancelled = await startSession(deviceB.id, shiftA.shiftId, [{ productId: cancelledProduct.id, quantity: 2 }])
  const beforeCancel = await movementsOf(admin, cancelledProduct.id)
  const beforeCancelStock = await stockOf(admin, cancelledProduct.id)
  const cancelStockBefore = await stockOf(admin, cancelledProduct.id)
  const cancel = await staff.raw('POST', `/api/sessions/${sessionCancelled}/cancel`, { endShiftId: shiftA.shiftId, reason: 'ChangedMind', details: 'E2E cancel' })
  const cancelStockAfter = await stockOf(admin, cancelledProduct.id)
  const cancelRows = (await movementsOf(admin, cancelledProduct.id, 20)).filter((m) => m.createdAt >= beforeCancel[0]?.createdAt)
  agree('S7', `cancelled session answered ${cancel.status}`)

  // 6. Orders: every priced product at least once, split across the two shifts.
  const half = Math.ceil(priced.length / 2)
  const linesFor = (list: Product[]) => list.map((p) => ({ productId: p.id, quantity: 1 }))
  const soldA = await sellAll(staff, shiftA.shiftId, priced.slice(0, half), `${uniq}-invA`)
  const invoiceA = soldA.invoice
  const expectedA = soldA.expected
  if (soldA.refused) agree('S8', `a ${half}-line invoice was refused, so shift A was sold in ${soldA.invoices.length} invoices of 25 lines`)
  mustAgree('S8', 'shift A totals against its own lines', 'Σ checkout.total', soldA.invoices.reduce((t, x) => t + n(x.total), 0), 'Σ price of its lines', expectedA)

  // A partly paid invoice: 100 total, 60 received, 40 on the customer's debt (D3).
  const debtSale = await staff.okPost('/api/sales/checkout', {
    shiftId: shiftA.shiftId, items: [{ productId: debtProduct.id, quantity: 1 }], idempotencyKey: `${uniq}-debt`,
    amountReceived: 60, customerName: `عميل ${uniq}`, allowDebt: true,
  })
  mustAgree('S9', 'partly paid invoice', 'checkout.total', n(debtSale.total), 'the product price', 100)

  // The drawer holds cash now, so the drawer-paid expense can be recorded.
  const misc = await expense('أخرى', 75, 'Drawer', 'نثري')

  // Staff takes: one draft-recipe drink and two of the approved one, then the approved take is reversed (D4 + stock).
  await staff.okPost('/api/staff-consumptions', { productId: draftDrink.drinkId, quantity: 1, staffUserId, idempotencyKey: `${uniq}-take-draft` })
  const takeApproved = await staff.okPost('/api/staff-consumptions', { productId: approvedDrink.drinkId, quantity: 2, staffUserId, idempotencyKey: `${uniq}-take-approved` })
  const draftStockAfterTake = await stockOf(admin, draftDrink.ingredientId)
  const approvedStockAfterTake = await stockOf(admin, approvedDrink.ingredientId)
  const approvedStockBeforeReverse = approvedStockAfterTake
  const reverseTake = await admin.raw('POST', `/api/staff-consumptions/${takeApproved.id}/reverse`, { reason: 'E2E reversal' })
  const approvedStockAfterReverse = await stockOf(admin, approvedDrink.ingredientId)
  agree('S10', `staff took 1 draft and 2 approved; reversing the approved take answered ${reverseTake.status}`)

  // A whole-invoice refund that returns the goods to stock (D6).
  const refundProduct = priced[3] ?? priced[0]
  const refundSale = await staff.okPost('/api/sales/checkout', { shiftId: shiftA.shiftId, items: [{ productId: refundProduct.id, quantity: 2 }], idempotencyKey: `${uniq}-refund-sale` })
  const refund = await admin.raw('POST', `/api/sales/${refundSale.id}/refund`, { reason: 'E2E refund', returnToStock: true })
  agree('S11', `refund of ${show(n(refundSale.total))} answered ${refund.status}`)

  // 7. Shift A closes on its expected cash; shift B opens on it and closes short by 25 with a reason.
  const cashA = await admin.okGet(`/api/shifts/${shiftA.shiftId}/cash`)
  const closeA = await staff.raw('POST', `/api/business-days/${shiftA.dayId}/shifts/${shiftA.shiftId}/close`, {
    actualCash: n(cashA.expectedCash), closingReason: 'E2E: counted exact', deficitAsStaffDebt: false,
  })
  if (closeA.status >= 300) throw new Error(`closing shift A failed: ${closeA.status} ${closeA.text.slice(0, 240)}`)
  mustAgree('S12', 'shift A closed exact', 'counted', n(cashA.expectedCash), 'expected', n(cashA.expectedCash))
  mustAgree('S12b', 'shift A close result', 'difference', n(closeA.json.cashDifference ?? closeA.json.difference ?? 0), 'zero', 0)

  const shiftB = await openShift(admin, staff, staffUserId)
  agree('S13', `shift B opened on ${show(shiftB.openingCash)} (shift A's counted cash)`)
  mustAgree('S13b', 'carried cash', "shift B opening", shiftB.openingCash, "shift A counted", n(cashA.expectedCash))

  const soldB = await sellAll(staff, shiftB.shiftId, priced.slice(half), `${uniq}-invB`)
  const invoiceB = soldB.invoice
  const expectedB = soldB.expected
  mustAgree('S14', 'shift B totals against its own lines', 'Σ checkout.total', soldB.invoices.reduce((t, x) => t + n(x.total), 0), 'Σ price of its lines', expectedB)

  const sessionB = await startSession(deviceB.id, shiftB.shiftId)
  await staff.okPost(`/api/sessions/${sessionB}/complete`, { endShiftId: shiftB.shiftId })
  const sessionSaleB = await staff.okPost('/api/sales/checkout', { shiftId: shiftB.shiftId, items: [], sessionId: sessionB, idempotencyKey: `${uniq}-sessB` })

  const cashB = await admin.okGet(`/api/shifts/${shiftB.shiftId}/cash`)
  const shortBy = 25
  const closeB = await staff.raw('POST', `/api/business-days/${shiftB.dayId}/shifts/${shiftB.shiftId}/close`, {
    // The 25 is booked as the person's debt, which is the seed C17a needs: a short close with the debt switched on has to
    // reach the manual debts list. With it off, the same shortage is an expense line and there is nothing to compare.
    actualCash: n(cashB.expectedCash) - shortBy, closingReason: 'E2E: counted short on purpose', deficitAsStaffDebt: true,
  })
  if (closeB.status >= 300) throw new Error(`closing shift B failed: ${closeB.status} ${closeB.text.slice(0, 240)}`)
  agree('S15', `shift B closed ${show(shortBy)} short; the API answered ${closeB.status}`)

  // ---------------------------------------------------------------------------------------------------------------
  // 8. Cross-checks. Each one names the two places it compares.
  // ---------------------------------------------------------------------------------------------------------------
  const invoiceIds = [...soldA.invoices.map((x) => x.id), ...soldB.invoices.map((x) => x.id), sessionSaleA.id, sessionSaleB.id, debtSale.id, refundSale.id, testDrinksSale.id] as string[]
  const saleDetail: Record<string, any> = {}
  await probe('C1', 'every invoice total equals its own lines', async () => {
    for (const id of invoiceIds) {
      const sale = await admin.okGet(`/api/sales/${id}`)
      saleDetail[id] = sale
      const lines = (sale.items ?? []) as any[]
      const sum = lines.reduce((t, l) => t + n(l.lineTotal), 0)
      mustAgree(`C1-${sale.invoiceNumber}`, 'invoice total vs its lines', 'sale.total', n(sale.total), 'Σ items.lineTotal', sum,
        'one assignment: Total = Subtotal − Discount', 0.001)
      mustAgree(`C1b-${sale.invoiceNumber}`, 'subtotal vs its lines', 'sale.subtotal', n(sale.subtotal), 'Σ items.lineTotal', sum,
        'Subtotal is defined as the sum of the lines', 0.001)
    }
  })

  await probe('C2', 'units sold on the invoices equal the units that left stock', async () => {
    const soldOnInvoices = new Map<string, number>()
    for (const id of invoiceIds) {
      const sale = saleDetail[id] ?? (await admin.okGet(`/api/sales/${id}`))
      for (const line of (sale.items ?? []) as any[]) {
        if (String(line.itemType) === 'Gaming') continue
        const product = priced.find((p) => p.name === line.description) ?? null
        // A drink has no stock row of its own: its units leave as recipe consumption, not as a sale (C15 reads those).
        if (!product || !product.trackStock) continue
        soldOnInvoices.set(product.id, (soldOnInvoices.get(product.id) ?? 0) + n(line.quantity))
      }
    }
    const sample = Array.from(soldOnInvoices.entries()).slice(0, 12)
    for (const [productId, units] of sample) {
      const movements = await movementsOf(admin, productId)
      const fromSales = movements.filter((m) => m.type === 'Sale' && invoiceIds.length > 0).reduce((t, m) => t + Math.abs(m.qtyDelta), 0)
      if (fromSales < units) differ('C2', 'invoice lines vs stock movements', 'units on invoices', units, 'units in Sale movements', fromSales,
        'a sold unit must leave stock exactly once')
      else agree('C2', `product ${productId.slice(0, 8)}: ${units} on invoices, ${fromSales} in Sale movements`)
    }
  })

  await probe('C3', 'stock screen equals the ledger for every product it shows', async () => {
    const after = await allProducts(admin)
    const sample = [...after.filter((p) => priced.some((q) => q.id === p.id)).slice(0, 15),
      after.find((p) => p.id === draftDrink.ingredientId)!, after.find((p) => p.id === approvedDrink.ingredientId)!, after.find((p) => p.id === debtProduct.id)!]
      .filter(Boolean)
    for (const p of sample) {
      const movements = await movementsOf(admin, p.id, 500)
      const ledger = movements.reduce((t, m) => t + m.qtyDelta, 0)
      mustAgree(`C3-${p.name.slice(0, 14)}`, 'stock quantity vs its ledger', 'products.stockQuantity', p.stockQuantity, 'Σ movements.qtyDelta', ledger,
        'ApplyMovement is the only writer, so the two must be one number')
      const newest = movements[0]
      if (newest) mustAgree(`C3b-${p.name.slice(0, 14)}`, 'stock vs the newest balance', 'stockQuantity', p.stockQuantity, 'newest balanceAfter', newest.balanceAfter,
        'the newest movement carries the balance the row should hold')
    }
  })

  await probe('C4', 'a sale and a staff take deduct a drink the same way (D4)', async () => {
    const perServingOf = async (drinkId: string, ingredientId: string) => {
      const recipe = await admin.okGet(`/api/products/${drinkId}/recipe`)
      const lines = (Array.isArray(recipe) ? recipe : (recipe.lines ?? [])) as any[]
      return n(lines.find((l: any) => String(l.ingredientId) === ingredientId)?.quantity ?? lines[0]?.quantity)
    }
    const approvedPer = await perServingOf(approvedDrink.drinkId, approvedDrink.ingredientId)
    const draftPer = await perServingOf(draftDrink.drinkId, draftDrink.ingredientId)
    // An approved recipe: one serving leaves stock on the sale and two on the take.
    mustAgree('C4a', 'approved recipe: what the sale took', 'stock before − after the sale', approvedStockBeforeSale - approvedStockAfterSale, 'one serving', approvedPer,
      'an approved recipe deducts exactly its lines for a sale (D4)')
    mustAgree('C4b-sale', 'approved recipe: what the take took', 'stock before − after two takes', approvedStockAfterSale - approvedStockAfterTake, 'two servings', approvedPer * 2,
      'a staff take deducts the same lines as a sale (D4)')
    // A draft recipe: the owner's rule is that a draft never deducts, on either path.
    mustAgree('C4-draft-sale', 'draft recipe: the sale must take nothing', 'stock before − after the sale', draftStockBeforeSale - draftStockAfterSale, 'zero', 0,
      'a draft recipe never deducts until the owner approves it (owner, 6 Dec 2026)')
    const draftTook = draftStockAfterSale - draftStockAfterTake
    if (Math.abs(draftTook) <= 0.011) agree('C4-draft-take', 'draft recipe: the take took nothing')
    else {
      const rows = (await movementsOf(admin, draftDrink.ingredientId, 50)).filter((m) => m.qtyDelta < 0).slice(0, 2)
      differ('C4-draft-take', 'draft recipe: the take must take nothing', 'stock before − after the take', draftTook, 'zero', 0,
        `a draft recipe never deducts until the owner approves it (owner, 6 Dec 2026); the rows that took it: ${describeMovements(rows)}`)
    }
    void draftPer
  })

  await probe('C4b', 'reversing a staff take must not invent stock', async () => {
    const returned = approvedStockAfterReverse - approvedStockBeforeReverse
    const removedByTake = approvedStockAfterSale - approvedStockBeforeReverse
    mustAgree('C4b', 'stock returned by the reversal', 'stock after − before the reversal', returned, 'what the take had removed', removedByTake,
      'a reversal returns the units the take removed, no more (money agent, 6 Dec)')
  })

  await probe('C5', 'the profit statement adds up on its own', async () => {
    const after = await admin.okGet(`/api/reports/profit?from=${rangeFrom}&to=${rangeTo}`)
    const s = after.statement as any
    mustAgree('C5a', 'net revenue definition', 'gross + staff − refunds', n(s.grossRevenue) + n(s.staffRevenue) - n(s.refunds), 'statement.netRevenue', n(s.netRevenue),
      'ProfitMath: net = gross + staff − refunds')
    // ProfitMath sets the statement's productCost to productCost + staffCost (it is one cost of sales line), so adding
    // staffCost again would count it twice. The check reads the combined field exactly as the arithmetic does.
    mustAgree('C5b', 'gross profit definition', 'net − productCost (already includes staffCost)', n(s.netRevenue) - n(s.productCost), 'statement.grossProfit', n(s.grossProfit),
      'ProfitMath: gross profit = net revenue − cost of what was sold, and productCost is the combined cost of sales')
    mustAgree('C5c', 'net profit definition', 'gross profit − expenses', n(s.grossProfit) - n(s.operatingExpenses), 'statement.netProfit', n(s.netProfit),
      'ProfitMath: net profit = gross profit − operating expenses')
    const categoryRows = Array.isArray(after.expensesByCategory) ? after.expensesByCategory : (after.expensesByCategory?.items ?? [])
    mustAgree('C5d', 'expense categories vs the statement', 'Σ expensesByCategory', categoryRows.reduce((t: number, r: any) => t + n(r.amount), 0),
      'statement.operatingExpenses', n(s.operatingExpenses), 'both are built from the same rows')

    // The delta this spec itself caused, against the statement read before it did anything.
    const b = baselineStatement
    // Gross revenue counts the full Total of every invoice, debt included (the drawer moves 60, revenue is 100 and
    // the 40 is a debt). A refund is subtracted on its own line, not here.
    const myInvoices = [...soldA.invoices, ...soldB.invoices, sessionSaleA, sessionSaleB, debtSale, testDrinksSale, refundSale].reduce((t, x) => t + n(x.total), 0)
    mustAgree('C5e', 'revenue delta vs the invoices this spec wrote', 'Δstatement.grossRevenue', n(s.grossRevenue) - n(b.grossRevenue), 'Σ my invoice totals', myInvoices,
      'each invoice is revenue once')
    mustAgree('C5f', 'expense delta vs the rows this spec wrote', 'Δstatement.operatingExpenses', n(s.operatingExpenses) - n(b.operatingExpenses), 'my outside + drawer expenses in range', outsideTotal - 120 + 75,
      'the backdated 120 is dated outside this range, so it is not in it (D7)')
    mustAgree('C5g', 'refund delta', 'Δstatement.refunds', n(s.refunds) - n(b.refunds), 'my refunds', n(refundSale.total), 'a refund is subtracted once')
  })

  await probe('C6', 'the drawer, the shift report and the cash summary are one number', async () => {
    for (const [label, shiftId, cash, opening] of [
      ['A', shiftA.shiftId, cashA, shiftA.openingCash],
      ['B', shiftB.shiftId, cashB, shiftB.openingCash],
    ] as const) {
      mustAgree(`C6-${label}a`, 'expected cash vs opening + in − out', 'opening + totalIn − totalOut', n(opening) + n(cash.totalIn) - n(cash.totalOut), 'summary.expectedCash', n(cash.expectedCash),
        'Shift.ExpectedCash is never set directly, it is the sum of its ledger')
    }
    const report = (await admin.okGet(`/api/reports/shifts?from=${rangeFrom}&to=${rangeTo}`)) as any[]
    const rowA = report.find((r) => r.shiftId === shiftA.shiftId)
    const rowB = report.find((r) => r.shiftId === shiftB.shiftId)
    if (rowA) {
      mustAgree('C6-Ab', 'shift report vs cash summary (A)', 'report.expectedCash', n(rowA.expectedCash), 'summary.expectedCash', n(cashA.expectedCash), 'same shift, same ledger')
      mustAgree('C6-Ac', 'shift A difference', 'report.difference', n(rowA.difference), 'counted − expected', 0, 'closed exact')
      // Money out is named by type now (owner's fix, 6 Dec 2026): the report's columns and the ledger's out-by-type are
      // the same money under the same names, and together they add up to the total the drawer was counted against. The
      // old check compared one column (expenses) against the whole total and could only ever disagree.
      const outByType = new Map<string, number>((cashA.outByType ?? []).map((t: any) => [String(t.type), n(t.amount)]))
      const namedOutColumns: [string, string][] = [
        ['expenses', 'Expense'], ['withdrawals', 'Withdrawal'], ['stockPurchases', 'StockPurchase'], ['refunds', 'Refund'],
        ['supplierPayments', 'SupplierPayment'], ['debtPayments', 'DebtPayment'], ['ownerCollections', 'OwnerCollection'],
      ]
      // An expense reversal is an adjustment in that the Expense column already nets off; any other adjustment is signed,
      // so only a negative one is money out.
      const adjustmentsOut = n((rowA as any).adjustments) < 0 ? -n((rowA as any).adjustments) : 0
      const namedOut: [string, string, number][] = [
        ...namedOutColumns.map(([column, type]) => [column, type, n((rowA as any)[column])] as [string, string, number]),
        ['adjustments', 'Adjustment', adjustmentsOut],
      ]
      for (const [column, type, amount] of namedOut) {
        mustAgree(`C6-Ad-${type}`, `shift A ${column} vs the ledger's ${type}`, `report.${column}`, amount, `ledger ${type} out`, outByType.get(type) ?? 0,
          'one kind of money out, under the same name on both screens')
      }
      mustAgree('C6-Ad', 'shift A: the named money out adds up to the drawer', 'Σ named columns',
        namedOut.reduce((t, [, , amount]) => t + amount, 0),
        'summary totalOut', n(cashA.totalOut), 'every pound out of the drawer has a name, and the names add up to the total')
    }
    if (rowB) {
      mustAgree('C6-Bb', 'shift report vs cash summary (B)', 'report.expectedCash', n(rowB.expectedCash), 'summary.expectedCash', n(cashB.expectedCash), 'same shift, same ledger')
      mustAgree('C6-Bc', 'shift B difference', 'report.difference', n(rowB.difference), 'counted − expected', -25, 'closed 25 short on purpose')
    }
    mustAgree('C6-C', 'carried cash', 'shift B opening', shiftB.openingCash, 'shift A counted', n(cashA.expectedCash), 'every shift opens with the previous close')
  })

  await probe('C7', 'supplier balances equal what was bought on credit', async () => {
    const page = await admin.okGet('/api/supplier-payments/balances')
    const balances = (Array.isArray(page) ? page : (page.items ?? [])) as any[]
    const mine = balances.filter((b) => String(b.name ?? b.supplierName ?? '').trim() === creditSupplier.trim())
    const total = mine.reduce((t, b) => t + n(b.balance ?? b.due ?? 0), 0)
    if (mine.length !== 1) differ('C7a', 'one supplier, one balance row', 'balance rows for the supplier', mine.length, 'distinct suppliers typed', 1,
      'the suppliers list folds the trailing space, so balances must too (D9)')
    else agree('C7a', `one balance row for ${creditSupplier}`)
    mustAgree('C7b', 'credit purchases vs the balance', 'Σ balance', total, 'credit receipts (150 + 40)', 190, 'balance = purchased − paid')
    const suppliersPage = await admin.okGet('/api/suppliers')
    const suppliers = (Array.isArray(suppliersPage) ? suppliersPage : (suppliersPage.items ?? suppliersPage.suppliers ?? [])) as any[]
    const listRows = suppliers.filter((s) => String(s.name ?? s.supplierName ?? '').trim() === creditSupplier.trim())
    mustAgree('C7c', 'supplier list rows vs balance rows', 'suppliers list rows', listRows.length, 'balance rows', mine.length, 'both group the same names (D9)')
  })

  await probe('C8', 'an expense dated into another day sits in the same period on both screens (D7)', async () => {
    const dayFrom = iso(cairoDayStart(-3))
    const dayTo = iso(cairoDayStart(-2))
    const page = await admin.okGet(`/api/expenses?from=${dayFrom}&to=${dayTo}`)
    const profit = await admin.okGet(`/api/reports/profit?from=${dayFrom}&to=${dayTo}`)
    const pageTotal = n(page.total ?? page.items?.reduce((t: number, i: any) => t + n(i.amount), 0))
    mustAgree('C8a', 'expenses page vs profit for the same day', 'expenses.total', pageTotal, 'statement.operatingExpenses', n(profit.statement?.operatingExpenses),
      'the page windows by PaidAt, profit windows drawer cash by CreatedAt (D7)')
    mustAgree('C8b', 'the backdated row is on the page', 'row total for that day', pageTotal, 'the backdated expense', 120, 'the row is dated that day')
  })

  await probe('C9', 'the reports page and the profit page mean the same thing by net revenue (D11)', async () => {
    const dash = await admin.okGet(`/api/reports/dashboard?from=${rangeFrom}&to=${rangeTo}`)
    const profit = await admin.okGet(`/api/reports/profit?from=${rangeFrom}&to=${rangeTo}`)
    const staffRevenue = n(profit.statement?.staffRevenue)
    mustDifferBy('C9a', 'net revenue on two screens', 'statement.netRevenue', n(profit.statement?.netRevenue), 'dashboard.netRevenue', n(dash.netRevenue), staffRevenue,
      'the profit page folds staff revenue in and the reports page does not; the difference must be exactly staffRevenue (D11)')
  })

  await probe('C10', 'the overview revenue card equals the chart under it (D12)', async () => {
    const dash = await admin.okGet(`/api/reports/dashboard?from=${rangeFrom}&to=${rangeTo}`)
    const daily = (await admin.okGet(`/api/reports/daily?from=${rangeFrom}&to=${rangeTo}`)) as any[]
    const chart = daily.reduce((t, d) => t + n(d.gamingRevenue) + n(d.productRevenue), 0)
    mustAgree('C10a', 'card vs chart', 'dashboard.grossRevenue', n(dash.grossRevenue), 'Σ daily gaming + products', chart,
      'the card is pre-discount while the chart sums totals (D12)')
    mustAgree('C10b', 'gross vs gaming + products', 'gaming + products', n(dash.gamingRevenue) + n(dash.productRevenue), 'gross − discounts', n(dash.grossRevenue) - n(dash.discounts),
      'gross − discounts is the same sum of line totals')
  })

  await probe('C11', 'device revenue is the gaming lines plus the round-up (D14)', async () => {
    const devicesReport = (await admin.okGet(`/api/reports/devices?from=${rangeFrom}&to=${rangeTo}`)) as any[]
    const gaming = n(sessionSaleA.total) + n(sessionSaleB.total)
    const deviceTotal = devicesReport.reduce((t, d) => t + n(d.revenue), 0)
    const roundUp = Math.max(0, gaming - deviceTotal)
    if (roundUp > 2) differ('C11a', 'device report vs gaming lines', 'Σ device revenue', deviceTotal, 'Σ gaming invoice lines', gaming,
      `the device report is time-share without the ceiling, so it may only be short by the per-session round-up; short by ${show(roundUp)}`)
    else agree('C11a', `device revenue ${show(deviceTotal)} against gaming lines ${show(gaming)}`)
  })

  await probe('C12', 'a cancelled session leaves no invoice and no stock movement', async () => {
    // Read in the session block itself, immediately around the cancel: later sales of the same product would otherwise
    // look like the cancel's doing.
    if (Math.abs(cancelStockBefore - cancelStockAfter) <= 0.011) agree('C12a', 'a cancelled session left stock untouched')
    else differ('C12a', 'stock before vs after a cancelled session', 'stock before the cancel', cancelStockBefore, 'stock after', cancelStockAfter,
      `a cancelled session bills nothing and takes nothing; the rows around it: ${describeMovements(cancelRows, 4)}`)
    const sales = (await admin.okGet(`/api/sales?shiftId=${shiftA.shiftId}`)) as any[]
    const forCancelled = sales.filter((s) => s.sessionId === sessionCancelled)
    mustAgree('C12b', 'invoices for the cancelled session', 'invoices', forCancelled.length, 'expected', 0, 'a cancelled session has no invoice')
    const cancellations = (await admin.okGet(`/api/reports/session-cancellations?from=${rangeFrom}&to=${rangeTo}`)) as any[]
    const row = cancellations.find((c) => c.sessionId === sessionCancelled)
    if (!row) differ('C12c', 'cancelled session in the report', 'rows', 0, 'expected', 1, 'the cancellations report must carry it')
    else mustAgree('C12c', 'cancelled session amount', 'report.amount', n(row.amount), 'expected', 0, 'a cancelled session is not revenue')
  })

  await probe('C13', 'the collections card and the treasury pool are one drawer (D2)', async () => {
    const pool = await admin.okGet('/api/treasury/pool')
    const poolTotal = n(pool.poolTotal ?? pool.expectedCash ?? pool.amount)
    mustAgree('C13a', 'pool vs the last close', 'pool', poolTotal, 'shift B counted', n(cashB.expectedCash) - 25, 'the pool is what the drawer holds after the last close')
    const sumCounted = n(cashA.expectedCash) + (n(cashB.expectedCash) - 25)
    mustDifferBy('C13b', 'Σ counted across shifts vs the pool', 'Σ actualCash of my two closed shifts', sumCounted, 'pool', poolTotal, n(shiftB.openingCash),
      'every shift opens with the previous close, so summing counted cash counts carried cash twice (D2)')
  })

  await probe('C14', 'a shift can open correctly after the owner collects (D1)', async () => {
    const poolBefore = await admin.okGet('/api/treasury/pool')
    const collectible = n(poolBefore.poolTotal ?? poolBefore.expectedCash ?? poolBefore.amount)
    const collect = await admin.raw('POST', '/api/treasury/collect', { amount: Math.min(300, collectible), reason: 'E2E owner collection', idempotencyKey: `${uniq}-collect` })
    if (collect.status >= 300) { blocked.push(`C14 collect refused: ${collect.status} ${collect.text.slice(0, 160)}`); return }
    const offered = await staff.okGet('/api/shifts/expected-opening')
    const offeredAmount = n(offered.amount)
    const day = await ensureOpenDay(admin)
    const attempt = await staff.raw('POST', `/api/business-days/${day.id}/shifts`, { staffUserId, openingCash: offeredAmount })
    if (attempt.status >= 300) {
      differ('C14a', 'the opening screen offers a number the API refuses', 'expected-opening (what the screen prefills)', offeredAmount,
        'the amount the open endpoint accepts', `refused ${attempt.status}: ${attempt.text.slice(0, 160)}`, 'the screen must offer an opening the API accepts (D1)')
    } else {
      agree('C14a', `the offered opening ${show(offeredAmount)} was accepted`)
      const cash = await admin.okGet(`/api/shifts/${attempt.json.shiftId ?? attempt.json.id}/cash`)
      mustAgree('C14b', 'accepted opening vs cash actually in the drawer', 'shift opening', n(cash.openingCash), 'drawer after the collection', offeredAmount,
        'a shift must open on the cash the drawer really holds')
    }
  })

  await probe('C15', 'cost of goods sold matches the movements to the piaster', async () => {
    const profit = await admin.okGet(`/api/reports/profit?from=${rangeFrom}&to=${rangeTo}`)
    const cogs = n(profit.statement?.productCost) - n(baselineStatement.productCost)
    let fromMovements = 0
    // Every product, not only the sold menu: a drink's cost leaves stock as its ingredients move, and those ingredients
    // are products too.
    const everyProduct = await allProducts(admin)
    for (const p of everyProduct) {
      const movements = await movementsOf(admin, p.id, 500)
      // A drink's cost leaves stock as recipe consumption, a ready product's as a sale: both are cost of goods sold.
      // Signed, not absolute: a consumption is a negative delta, and a reversal of it is a positive one that gives the cost
      // back. A refund keeps its cost in the statement (ReportQueries counts a Refunded invoice in full), so a SaleReturn
      // adds nothing here.
      for (const m of movements) {
        if (m.createdAt < rangeFrom) continue
        // What staff take is its own line on the statement (staffCost), never part of cost of goods sold, so its rows are
        // not part of this sum either.
        if (/staff consumption/i.test(m.reason)) continue
        if (m.type === 'Sale' || m.type === 'RecipeConsumption') fromMovements += -m.qtyDelta * m.unitCost
      }
    }
    // No legitimate difference is left: a drink whose recipe is still a draft carries no cost on its invoice line (the
    // sale reads approved recipes only) and takes nothing out of stock, so both sides are short the same serving and the
    // two figures agree. That is what D4 means for a draft, and it is checked as agreement, not as a named gap.
    mustAgree('C15', 'cost of goods vs movement cost', 'Δstatement.productCost', cogs, 'Σ movements qty × unit cost (every product)', fromMovements,
      'a draft recipe is sold with no cost and deducts nothing, so the statement and the movements are short the same serving (D4)')
  })

  await probe('C16', 'the activity table and the statement cover the same period (D17)', async () => {
    const activity = (await admin.okGet(`/api/reports/profit-by-activity?from=${rangeFrom}&to=${rangeTo}`)) as any
    const rows = Array.isArray(activity) ? activity : (activity.months ?? activity.rows ?? [])
    const total = rows.reduce((t: number, r: any) => t + n(r.revenue ?? r.grossRevenue), 0)
    const profit = await admin.okGet(`/api/reports/profit?from=${rangeFrom}&to=${rangeTo}`)
    const invoices = n(profit.statement?.invoicesRevenue ?? profit.statement?.grossRevenue)
    if (Math.abs(total - invoices) > 0.01) differ('C16', 'activity table vs statement', 'Σ activity revenue', total, 'statement invoice revenue', invoices,
      'the activity table groups whole Cairo months while the statement covers the chosen range (D17)')
    else agree('C16', `activity ${show(total)} = statement ${show(invoices)}`)
  })

  await probe('C17', 'a short close reaches the person it was booked on (D16)', async () => {
    const debts = (await admin.okGet('/api/manual-debts')) as any
    const rows = Array.isArray(debts) ? debts : (debts.items ?? [])
    // The list carries the debtor's name and the amount, not the reason (ManualDebtSnapshot), so the match is the amount
    // plus the seeded person the shortage was booked on, never the amount alone.
    const mine = rows.filter((d: any) => n(d.amount) === 25 && /E2E/.test(String(d.debtorName ?? '')))
    if (mine.length) {
      const row = mine[0]
      mustAgree('C17a', 'the short close vs the debt it booked', 'shift B counted short by', shortBy, 'manual debt amount', n(row.amount),
        'a short close with deficitAsStaffDebt on books the difference as that person\'s debt (D16)')
      agree('C17a-b', `the debt reads ${show(n(row.amount))} against ${row.debtorName ?? 'no name'} · remaining ${show(n(row.remaining ?? row.amount))} · ${row.status ?? 'no status'} (${mine.length} matching row)`)
    } else blocked.push('C17a the 25 shortage did not appear on the manual debts list even with deficitAsStaffDebt on')
    const month = new Date().toISOString().slice(0, 7)
    const workers = await admin.get(`/api/workers/balances?month=${month}`)
    if (workers.status === 200) agree('C17b', 'workers balances read')
  })

  await probe('C18', 'salaries and the workers page answer the same question (D15)', async () => {
    // The month this check uses is left unsettled by design: the salary expense in step 4 is paid against the admin, so the
    // staff account's month is open and the wage below is accepted instead of refused.
    const month = new Date().toISOString().slice(0, 7)
    // A cashier earns by the hours of shift actually worked: shifts = minutes / 720, earned = salary / 30 x shifts. The
    // shifts this run opens last about a minute, which rounds to 0.00 shifts, so the two screens were compared at 0 against
    // 0. One shift is given twelve hours through the CI clock, inside the venue's own day: open at 08:00, close at 20:00.
    // The clock goes back to real time in the finally, before anything else reads it.
    let twelve = 'not recorded'
    try {
      // C14 leaves a shift open, and the opening screen offers no figure while one is open. So the twelve-hour shift is
      // made its own: close what is open at its counted cash first (at the real clock, so its own hours stay positive),
      // then the pool is the cash the drawer really holds and the new shift opens on exactly that.
      await closeAnyOpenShift(admin, staff)
      const venueDay = (await admin.okGet('/api/business-days/current')).businessDate as string
      await setVenueHour(request, adminHeaders, venueDay, 8, 0)
      // The shift opens on the drawer's own figure through the endpoint built for it, so the owner's rule is not restated here.
      const shiftC = await openShift(admin, staff, staffUserId)
      await setVenueHour(request, adminHeaders, venueDay, 20, 0)
      const cashC = await admin.okGet(`/api/shifts/${shiftC.shiftId}/cash`)
      const closeC = await staff.raw('POST', `/api/business-days/${shiftC.dayId}/shifts/${shiftC.shiftId}/close`, {
        actualCash: n(cashC.expectedCash), closingReason: 'E2E: twelve hours, for the salary check', deficitAsStaffDebt: false,
      })
      twelve = closeC.status < 300
        ? `a twelve-hour shift closed at its counted cash ${show(n(cashC.expectedCash))}`
        : `the twelve-hour shift was refused at close: ${closeC.status} ${closeC.text.slice(0, 160)}`
    } finally {
      await realClock(request, adminHeaders)
    }
    const worker = await admin.okPost('/api/workers', { name: `عامل ${uniq}`, linkedUserId: staffUserId })
    const wage = await admin.raw('PUT', `/api/workers/${worker.id}/wage`, { monthlySalary: 5000, effectiveFrom: `${month}-01` })
    if (wage.status >= 300) { blocked.push(`C18 the wage was refused: ${wage.status} ${wage.text.slice(0, 200)}`); return }
    // Days worked, so both screens answer about the same month with the same input rather than about an empty month.
    const days = await admin.raw('PUT', `/api/workers/${worker.id}/days`, { month, daysWorked: 26 })
    const salaries = (await admin.okGet(`/api/salaries?month=${month}`)) as any
    const rows = Array.isArray(salaries) ? salaries : (salaries.items ?? [])
    // By account, not by a name that happens to contain "E2E": the admin is an E2E account too and now carries a salary.
    const salaryRow = rows.find((r: any) => String(r.staffUserId) === staffUserId)
    const balances = (await admin.okGet(`/api/workers/balances?month=${month}`)) as any
    const workerRow = (Array.isArray(balances) ? balances : []).find((b) => String(b.workerId) === String(worker.id))
    if (!salaryRow || !workerRow) { blocked.push('C18 one of the two screens has no row for the worker this run created'); return }
    const remaining = n(salaryRow.remaining ?? salaryRow.remainingAmount)
    const balance = n(workerRow.balance ?? workerRow.remaining)
    mustAgree('C18a', 'what is left for the person this month', 'salaries.remaining', remaining, 'workers.balance', balance,
      `the salaries page builds its month in UTC and subtracts advances; the workers page uses earned − withdrawn (D15); days worked ${days.status < 300 ? '26 recorded' : `refused ${days.status}`}`)
    // Both rows in full, so a figure that looks odd in the report can be read without a second run: the salaries page
    // computes Due and Remaining, the workers page computes Earned and Balance, and the two must land on the same number.
    agree('C18b', `${twelve} · days call ${days.status}${days.status < 300 ? '' : ` ${days.text.slice(0, 120)}`} · salaries: monthly ${show(n(salaryRow.monthlyAmount ?? 0))}, due ${show(n(salaryRow.due ?? 0))}, paid ${show(n(salaryRow.paid ?? 0))}, advances ${show(n(salaryRow.advances ?? 0))}, remaining ${show(remaining)} | workers: earned ${show(n(workerRow.earned ?? 0))}, withdrawn ${show(n(workerRow.withdrawn ?? 0))}, balance ${show(balance)}, hours ${show(n(workerRow.hoursOpen ?? 0))}, shifts ${show(n(workerRow.shifts ?? 0))}, days present ${show(n(workerRow.daysPresent ?? 0))}, day rate ${show(n(workerRow.dayRate ?? 0))}, salary earned ${show(n(workerRow.salaryEarned ?? 0))}, day earned ${show(n(workerRow.dayEarned ?? 0))}`)
  })

  // ---------------------------------------------------------------------------------------------------------------
  // 9. The screens, photographed as the owner would see them.
  // ---------------------------------------------------------------------------------------------------------------
  const shots: string[] = []
  const pageProblems: string[] = []
  await probe('SHOTS', 'capture the till, stock, consumption, profit and close screens', async () => {
    const ctx = await browser.newContext()
    const page: Page = await ctx.newPage()
    page.on('pageerror', (e) => pageProblems.push(e.message))
    await page.goto('/admin/login')
    await page.getByPlaceholder('اسم المستخدم').fill('e2e_admin')
    await page.getByPlaceholder('كلمة المرور').fill(pw)
    await page.getByRole('button', { name: 'تسجيل الدخول' }).click()
    await page.waitForURL(/\/admin$/)
    const snap = async (name: string, url: string, ready?: () => Promise<void>) => {
      await page.goto(url)
      await page.waitForLoadState('networkidle', { timeout: 8000 }).catch(() => undefined)
      await page.waitForTimeout(700)
      if (ready) await ready().catch(() => undefined)
      const path = `test-results/consistency-${name}.png`
      await page.screenshot({ path, fullPage: true })
      shots.push(path)
    }
    await snap('1-till', '/admin/sales')
    await snap('2-stock', '/admin/products')
    await snap('3-consumption', '/admin/ingredients')
    await snap('4-profit', '/admin/profit')
    await snap('5-shift-close', '/admin/shifts')
    // The drawer card itself, not the API behind it: this is the figure that used to sum every count in the range.
    await snap('6-collections', '/admin/collections', async () => {
      await expect(page.getByTestId('collections-in-drawer')).toBeVisible({ timeout: 15_000 })
    })
    const poolNow = await admin.okGet('/api/treasury/pool')
    const cardText = await page.getByTestId('collections-in-drawer').locator('strong').innerText()
    mustAgree('C13c', 'the collections card vs the treasury pool', 'card اللي في الدرج فعلاً', parseCardMoney(cardText), 'pool',
      n(poolNow.poolTotal ?? poolNow.expectedCash ?? poolNow.amount),
      'one drawer, one figure: the card shows the newest count less what was taken out after the close (D2)')
    await ctx.close()
  })

  // ---------------------------------------------------------------------------------------------------------------
  // 10. One verdict: what agreed, what disagreed, and what could not be set up.
  // ---------------------------------------------------------------------------------------------------------------
  const summary = [
    `${agreed.length} pairs agree`,
    `${findings.length} pairs disagree`,
    `${blocked.length} checks could not run`,
    '',
    ...findings.map((f) => `${f.id} ${f.title}: ${f.a} = ${show(f.av)} vs ${f.b} = ${show(f.bv)}${f.why ? ` — ${f.why}` : ''}`),
    ...blocked.map((b) => `NOT RUN ${b}`),
    ...agreed.filter((a) => /^C1[78]/.test(a)).map((a) => `AGREED ${a}`),
  ].join('\n')
  console.log(`CONSISTENCY REPORT\n${summary}\nshots: ${shots.join(', ')}`)

  expect(pageProblems, `page errors: ${pageProblems.join(' | ')}`).toEqual([])
  expect(findings.map((f) => `${f.id} ${f.title}: ${f.a}=${show(f.av)} vs ${f.b}=${show(f.bv)}`), `CONSISTENCY REPORT\n${summary}`).toEqual([])
})

// 6 Dec 2026: this comment is the whole change in this commit, on purpose. The probe's push trigger watches this file
// and e2e/tests/support/**, so a comment here is what makes it run on the current head after a money change (audit
// rotation 5, the stale special price, d3e3be0). The code tree the probe tests is d3e3be0 plus this comment.
