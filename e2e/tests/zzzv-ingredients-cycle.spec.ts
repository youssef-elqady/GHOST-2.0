import { expect, test } from '@playwright/test'
import { API, adminPage, openShiftWithDrawer, pw, settle, staffPage } from './support/helpers'

// The owner's question of 3 Dec 22:39: does selling a drink really take its raw ingredients out of stock, and is the
// whole cycle visible? This walks it in one run and leaves a screenshot at every stage:
// ingredient created, delivery into its stock, recipe set, drink sold, ingredient stock down, movement in the ledger,
// cost on the drink list. Data is asserted through the API; the screenshots are the proof a person can read.
test('the ingredients cycle: delivery, stock, recipe, sale deduction, reports', async ({ browser, request }) => {
  test.setTimeout(240_000)
  const login = async (u: string) => (await (await request.post(`${API}/api/auth/login`, { data: { username: u, password: pw }, headers: { 'X-GHOST-Request': '1' } })).json()).accessToken as string
  const A = { Authorization: `Bearer ${await login('e2e_admin')}`, 'X-GHOST-Request': '1' }
  const S = { Authorization: `Bearer ${await login('e2e_staff')}`, 'X-GHOST-Request': '1' }

  await request.post(`${API}/api/business-days`, { data: { businessDate: new Date().toISOString().slice(0, 10) }, headers: A })
  await openShiftWithDrawer(request, S, A)
  const shiftId = (await (await request.get(`${API}/api/shifts/current`, { headers: S })).json()).id as string

  const stamp = Date.now().toString().slice(-6)
  const ingredientName = `خامة دورة ${stamp}`
  const drinkName = `مشروب دورة ${stamp}`

  // 1. An ingredient (raw material) and a drink that will be made from it.
  const ing = await (await request.post(`${API}/api/ingredients`, { headers: A, data: { name: ingredientName, unit: 'كجم' } })).json()
  expect(ing.id, 'the ingredient was created').toBeTruthy()
  const drink = await (await request.post(`${API}/api/products`, { headers: A, data: { name: drinkName, category: 'مشروبات', unit: 'كوب', salePrice: 40, trackStock: false } })).json()
  expect(drink.id, 'the drink was created').toBeTruthy()

  // 2. The recipe: a quarter kilo of the ingredient per cup.
  expect((await request.put(`${API}/api/products/${drink.id}/recipe/${ing.id}`, { headers: A, data: { quantity: 0.25 } })).status(), 'recipe line').toBeLessThan(300)
  // Owner, 6 Dec 2026: a recipe loads as a DRAFT and deducts nothing until it is approved. The line above made it a draft;
  // this spec sells the drink, so it approves the recipe the way the admin does after weighing it in the venue.
  const draftRecipe = await (await request.get(`${API}/api/products/${drink.id}/recipe`, { headers: A })).json() as { recipeStatus?: string }
  expect(draftRecipe.recipeStatus, 'a new recipe is a draft').toBe('Draft')
  expect((await request.post(`${API}/api/products/${drink.id}/recipe/approve`, { headers: A })).status(), 'recipe approval').toBeLessThan(300)
  const approvedRecipe = await (await request.get(`${API}/api/products/${drink.id}/recipe`, { headers: A })).json() as { recipeStatus?: string }
  expect(approvedRecipe.recipeStatus, 'the approved recipe deducts from now on').toBe('Approved')

  // Ingredients live in their own list now, not among the products the POS sells.
  const stockOf = async (id: string): Promise<number> => {
    const body = await (await request.get(`${API}/api/ingredients?search=${encodeURIComponent(ingredientName)}`, { headers: A })).json() as { items?: { id: string; stockQuantity: number }[] } | { id: string; stockQuantity: number }[]
    const rows = Array.isArray(body) ? body : body.items ?? []
    return rows.find((p) => p.id === id)?.stockQuantity ?? Number.NaN
  }

  // 3. A delivery of the ingredient, recorded by staff on their open shift, lands in its own stock.
  const receipt = await request.post(`${API}/api/stock-receipts`, {
    headers: S,
    data: { shiftId, supplierName: `مورد دورة ${stamp}`, idempotencyKey: `ing-cycle-${stamp}`, items: [{ productId: ing.id, quantity: 5, unitCost: 20 }] },
  })
  expect(receipt.status(), 'the delivery was recorded').toBeLessThan(300)
  expect(await stockOf(ing.id), 'the delivery put five kilos in the ingredient stock').toBe(5)

  // Stage 0, where a delivery actually starts: the staff intake picker separates raw materials from ready products.
  const staff = await staffPage(browser)
  try {
    await staff.page.getByRole('button', { name: /توريد المخزون/ }).first().click()
    await settle(staff.page)
    await staff.page.getByLabel('الخامة أو المنتج', { exact: true }).fill(ingredientName.slice(0, 8))
    await settle(staff.page)
    await expect(staff.page.getByTestId('intake-group-خامات'), 'the picker shows the خامات tab').toBeVisible()
    await expect(staff.page.getByTestId('intake-group-منتجات جاهزة'), 'and the منتجات جاهزة tab next to it').toBeVisible()
    await expect(staff.page.getByTestId('intake-group-خامات'), 'خامات is the open tab').toHaveAttribute('aria-selected', 'true')
    await expect(staff.page.getByTestId('intake-option').first(), 'the new ingredient is listed under خامات').toContainText(ingredientName.slice(0, 8))
    await staff.page.screenshot({ path: 'test-results/cycle-0-intake-groups.png', fullPage: true })
  } finally {
    await staff.ctx.close()
  }

  const { ctx, page } = await adminPage(browser)
  try {
    // Stage 1: the ingredient exists as a raw material, not as something on sale.
    await page.goto('/admin/catalog')
    await settle(page)
    // Scoped to the section tablist: the open-pages strip at the top of the admin shell also carries a tab named
    // الخامات once /admin/ingredients has been visited, and an unscoped locator then matches two controls.
    await page.getByRole('tablist', { name: 'الأقسام والخامات' }).getByRole('tab', { name: 'الخامات' }).click()
    await settle(page)
    await page.screenshot({ path: 'test-results/cycle-1-ingredient-in-catalog.png', fullPage: true })

    // Stage 2: its stock after the delivery, read on the ingredients page (raw materials left the products list).
    const openIngredient = async () => {
      await page.goto('/admin/ingredients')
      await settle(page)
      const row = page.getByTestId('ingredients-table').locator('tbody tr', { hasText: ingredientName }).first()
      await expect(row, 'the ingredient is on the ingredients page, with its own stock').toBeVisible()
      return row
    }
    const ingRow = await openIngredient()
    await expect(ingRow.locator('td').nth(3), 'the stock column shows the delivered kilos').toContainText('5')
    await page.screenshot({ path: 'test-results/cycle-2-stock-after-delivery.png', fullPage: true })

    // Stage 3: the drink's recipe, as the admin sees it.
    await page.goto('/admin/catalog')
    await settle(page)
    await page.getByRole('tab', { name: 'مكونات المشروبات' }).click()
    await settle(page)
    await page.getByPlaceholder(/بحث/).first().fill(drinkName).catch(() => undefined)
    await settle(page)
    await page.screenshot({ path: 'test-results/cycle-3-recipe.png', fullPage: true })

    // 4. Selling one cup takes the recipe quantity out of the ingredient stock, at checkout.
    const sale = await request.post(`${API}/api/sales/checkout`, {
      headers: S,
      data: { shiftId, items: [{ productId: drink.id, quantity: 1 }], idempotencyKey: `ing-cycle-sale-${stamp}` },
    })
    expect(sale.status(), 'the drink was sold').toBeLessThan(300)
    expect(await stockOf(ing.id), 'one cup took exactly a quarter kilo out of the ingredient stock').toBe(4.75)

    // Stage 4 and 5: the stock after the sale, and the movement that took it, in the same drawer.
    await openIngredient()
    await page.screenshot({ path: 'test-results/cycle-4-stock-after-sale.png', fullPage: true })

    const movements = await (await request.get(`${API}/api/products/${ing.id}/movements?take=50`, { headers: A })).json() as { type: string; qtyDelta: number; reason: string }[]
    const used = movements.find((m) => /Sale/i.test(m.reason) && m.qtyDelta < 0)
    expect(used, 'the sale left a consumption row on the ingredient').toBeTruthy()
    expect(Math.abs(used!.qtyDelta), 'the consumption is the recipe quantity').toBe(0.25)
    // The movement ledger lives in the product drawer on /admin/products, and a raw material has no screen of its own
    // for movements yet (its page shows stock, unit and pack only). So the ledger is read on the drink that used it: the
    // sale row is there, with the reason the server recorded. The ingredient's own consumption row is checked above.
    const drinkMoves = await (await request.get(`${API}/api/products/${drink.id}/movements?take=50`, { headers: A })).json() as { type: string; qtyDelta: number; reason: string }[]
    // a873f4d (owner's rule): a made drink is not a stock item, so its own row carries no sale movement at all - the
    // ingredients are what left the shelf. This is a smoke check, not evidence for that fix: this spec creates the drink
    // with trackStock:false, so it cannot exercise the made-item path. The proof for a873f4d is the handler test
    // SaleHandlerIdempotencyTests.A_made_drink_whose_row_tracks_stock_is_sold_without_moving_its_own_row.
    expect(drinkMoves, 'a made drink leaves no movement on its own row').toHaveLength(0)
    await page.goto('/admin/products')
    await settle(page)
    await page.getByLabel('بحث عن منتج').fill(drinkName)
    await settle(page)
    const drinkArticle = page.locator('article.calm-device-row', { hasText: drinkName }).first()
    await expect(drinkArticle, 'the drink is on the products page').toBeVisible()
    await drinkArticle.getByRole('button', { name: 'تفاصيل' }).click()
    await page.getByRole('button', { name: 'حركات' }).first().click()
    await expect(page.getByRole('heading', { name: 'حركات المخزون' }).first(), 'the ledger opens in the drawer').toBeVisible()
    // The drink's own ledger has no sale row to show, because there is no sale movement on it.
    await expect(page.locator('table.admin-data-table tbody tr', { hasText: /Sale GS-/ }), 'the drink ledger carries no sale row').toHaveCount(0)
    await page.screenshot({ path: 'test-results/cycle-5-movements.png', fullPage: true })

    // Stage 6: opening the drink itself shows what is in it, how much, and what the drink costs (his 22:46(b)).
    await page.goto('/admin/products')
    await settle(page)
    // The products search has no placeholder at all: it is a label plus aria-label "بحث عن منتج" (admin-products.tsx:100),
    // so a placeholder locator could never have matched it. The stage above already uses this same accessible name.
    await page.getByLabel('بحث عن منتج').fill(drinkName)
    await settle(page)
    const drinkRow = page.locator('article.calm-device-row', { hasText: drinkName }).first()
    await expect(drinkRow, 'the drink is on the products list').toBeVisible()
    await drinkRow.getByRole('button', { name: 'تفاصيل' }).click()
    await settle(page)
    const recipeBox = page.getByTestId('product-recipe')
    await expect(recipeBox, 'the drink shows its ingredients').toBeVisible()
    await expect(recipeBox.getByText(ingredientName)).toBeVisible()
    await expect(page.getByTestId('product-recipe-cost'), 'the drink shows its total cost').toContainText('5')
    await page.screenshot({ path: 'test-results/cycle-6-drink-card.png', fullPage: true })

    // Stage 7: the cost of the drink, from the ingredient's purchase price.
    const costs = await (await request.get(`${API}/api/recipes/costs`, { headers: A })).json() as { productId?: string; id?: string; name?: string; cost?: number }[]
    const drinkCost = costs.find((c) => (c.productId ?? c.id) === drink.id)
    expect(drinkCost, 'the drink is on the cost list because it has a recipe').toBeTruthy()
    await page.goto('/admin/profit')
    await settle(page)
    await page.screenshot({ path: 'test-results/cycle-7-cost-and-margin.png', fullPage: true })
  } finally {
    await ctx.close()
  }
})
