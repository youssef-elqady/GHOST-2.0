import { apiRequest } from '@/lib/ghost-api'

/*
 * API contract for customers, staff debts, special prices and worker withdrawals.
 * These endpoints are written in the backend branch and have never been run against a real server.
 * Staff-facing responses carry only what staff may see; the server enforces it, not the UI.
 */
const json = (v: unknown): RequestInit => ({ method: 'POST', body: JSON.stringify(v) })
const put = (v: unknown): RequestInit => ({ method: 'PUT', body: JSON.stringify(v) })
const enc = encodeURIComponent

export type Customer = { id: string; name: string; phone?: string | null; isActive?: boolean }
export function listCustomers(token: string, search = '', includeInactive = false) { const q = [search.trim() ? `search=${enc(search.trim())}` : '', includeInactive ? 'includeInactive=true' : ''].filter(Boolean).join('&'); return apiRequest<Customer[]>(`/api/customers${q ? `?${q}` : ''}`, undefined, token) }
export function updateCustomer(token: string, id: string, input: { name: string; phone: string | null }) { return apiRequest<unknown>(`/api/customers/${enc(id)}`, { method: 'PUT', body: JSON.stringify(input) }, token) }
export function setCustomerActive(token: string, id: string, active: boolean) { return apiRequest<unknown>(`/api/customers/${enc(id)}/${active ? 'reactivate' : 'deactivate'}`, { method: 'POST', body: JSON.stringify({}) }, token) }
/** Same normalized name returns the existing customer instead of a duplicate. */
export function createCustomer(token: string, input: { name: string; phone?: string }) { return apiRequest<Customer>('/api/customers', json(input), token) }

/** Staff view of debts: one row per customer, name and remaining only. Settled customers are not returned. */
export type StaffDebt = { customerId: string; customerName: string; remaining: number }
export function getStaffDebts(token: string) { return apiRequest<{ items: StaffDebt[] }>('/api/staff/debts', undefined, token) }
/** Paid against the customer's oldest open invoices first, into the caller's open shift. Never above the remaining. */
export function recordStaffDebtPayment(token: string, customerId: string, input: { amount: number; note?: string; idempotencyKey: string }) {
  return apiRequest<StaffDebt>(`/api/staff/debts/${enc(customerId)}/payments`, json(input), token)
}

export type SpecialProductRow = { productId: string; name: string; salePrice: number; specialPrice: number | null }
export type SpecialRateRow = { rateId: string; deviceName: string; playType: string; hourlyRate: number; specialHourlyRate: number | null }
/** Admin only. Staff never receive this list. */
export function getSpecialPrices(token: string) { return apiRequest<{ products: SpecialProductRow[]; deviceRates: SpecialRateRow[] }>('/api/special-prices', undefined, token) }
export function setProductSpecialPrice(token: string, productId: string, specialPrice: number | null) { return apiRequest<SpecialProductRow>(`/api/special-prices/products/${enc(productId)}`, put({ specialPrice }), token) }
export function setRateSpecialPrice(token: string, rateId: string, specialHourlyRate: number | null) { return apiRequest<SpecialRateRow>(`/api/special-prices/device-rates/${enc(rateId)}`, put({ specialHourlyRate }), token) }

export type SpecialUse = { saleId: string; invoiceNumber: string; at: string; customerName: string; cashierName: string | null; total: number; difference: number }
export type SpecialUsesDay = { date: string; items: SpecialUse[]; count: number; totalDifference: number }
export function getSpecialUses(token: string, date: string) { return apiRequest<SpecialUsesDay>(`/api/special-prices/uses?date=${enc(date)}`, undefined, token) }

export type Worker = { id: string; name: string }
export function renameProduct(token: string, id: string, name: string) { return apiRequest<unknown>(`/api/products/${enc(id)}/name`, { method: 'PUT', body: JSON.stringify({ name }) }, token) }
export function renameWorker(token: string, id: string, name: string) { return apiRequest<unknown>(`/api/workers/${enc(id)}/name`, { method: 'PUT', body: JSON.stringify({ name }) }, token) }
export function listWorkers(token: string) { return apiRequest<Worker[]>('/api/workers', undefined, token) }
/** Admin only. linkedUserId ties the person to a staff account (a cashier). Leave it out for a helper. */
export function createWorker(token: string, input: { name: string; linkedUserId?: string }) { return apiRequest<Worker>('/api/workers', json(input), token) }
export type WorkerEntry = { id: string; amount: number; note: string | null; reason: string | null; createdAt: string; cashierName: string | null; isReversal: boolean; isReversed: boolean }
export function listWorkerEntries(token: string, workerId: string, month: string) { return apiRequest<WorkerEntry[]>(`/api/workers/${enc(workerId)}/withdrawals?month=${enc(month)}`, undefined, token) }
export type MyWorkerWithdrawal = { id: string; workerName: string; amount: number; note: string | null; createdAt: string }
export function listMyWorkerWithdrawals(token: string) { return apiRequest<MyWorkerWithdrawal[]>('/api/worker-withdrawals/mine', undefined, token) }
export function recordWorkerWithdrawal(token: string, input: { workerId: string; amount: number; note?: string; idempotencyKey: string }) { return apiRequest<MyWorkerWithdrawal>('/api/worker-withdrawals', json(input), token) }

export type WorkerBalance = { workerId: string; name: string; monthlySalary: number | null; hoursOpen: number; shifts: number; shiftsFromCashier: boolean; earned: number; withdrawn: number; balance: number; isStaffAccount?: boolean; dayRate?: number | null; daysPresent?: number }
/** Admin only. balance = earned (monthly salary / 30 x shifts; 1 shift = 12 open cashier hours) minus withdrawn in that month. */
export function getWorkerBalances(token: string, month: string) { return apiRequest<WorkerBalance[]>(`/api/workers/balances?month=${enc(month)}`, undefined, token) }
export function setWorkerWage(token: string, workerId: string, input: { monthlySalary: number; effectiveFrom: string }) { return apiRequest<unknown>(`/api/workers/${enc(workerId)}/wage`, put(input), token) }
export function deactivateWorker(token: string, workerId: string) { return apiRequest<unknown>(`/api/workers/${enc(workerId)}/deactivate`, { method: 'POST' }, token) }
export function setWorkerDays(token: string, workerId: string, input: { month: string; daysWorked: number }) { return apiRequest<unknown>(`/api/workers/${enc(workerId)}/days`, put(input), token) }

/* POS categories (tiles), ingredients and recipes. Written against the V2C backend; never run against a real server yet. */
export type ApiCategory = { id: string; name: string; iconKey: string; sortOrder: number; isHidden: boolean; builtInKey: string | null }
export function getCategories(token: string) { return apiRequest<ApiCategory[]>('/api/categories', undefined, token) }
export function createCategory(token: string, input: { name: string; iconKey: string }) { return apiRequest<ApiCategory>('/api/categories', json(input), token) }
export function updateCategory(token: string, id: string, input: { name?: string; iconKey?: string; isHidden?: boolean }) { return apiRequest<ApiCategory>(`/api/categories/${enc(id)}`, put(input), token) }
export function moveCategoryProducts(token: string, id: string, toCategoryId: string) { return apiRequest<{ moved: number }>(`/api/categories/${enc(id)}/move-products`, json({ toCategoryId }), token) }
export function deleteCategory(token: string, id: string) { return apiRequest<unknown>(`/api/categories/${enc(id)}`, { method: 'DELETE' }, token) }
export type IngredientUnitKindName = 'Weight' | 'Volume' | 'Piece'
export function createIngredient(token: string, input: { name: string; unit?: string; unitKind?: IngredientUnitKindName }) { return apiRequest<{ id: string; name: string; unit: string }>('/api/ingredients', json(input), token) }
/** One row of the ingredients module: its unit, its pack, its stock, its cost and how many drinks use it. */
export type ApiIngredient = { id: string; name: string; unitKind: IngredientUnitKindName | null; unit: string; packName: string | null; packSize: number | null; stockQuantity: number; avgCost: number; trackStock: boolean; usedInDrinks: number }
export function listIngredients(token: string) { return apiRequest<ApiIngredient[]>('/api/ingredients', undefined, token) }
/** The drinks that use one ingredient, with the amount per serving and what that amount costs. */
export type ApiIngredientUsage = { drinkId: string; drinkName: string; quantity: number; unit: string; lineCost: number }
export function getIngredientUsage(token: string, id: string) { return apiRequest<ApiIngredientUsage[]>(`/api/ingredients/${enc(id)}/usage`, undefined, token) }
/** One row of an ingredient's movement ledger. Quantities are in the ingredient's base unit; the pack figures are null when it has no pack. */
export type ApiIngredientLedgerRow = { id: string; at: string; kind: string; movementType: string; quantity: number; quantityInPacks: number | null; referenceKind: string; reference: string; userId: string; userName: string | null; balanceAfter: number; balanceAfterInPacks: number | null }
export type ApiIngredientLedger = { ingredientId: string; name: string; unit: string; packName: string | null; packSize: number | null; currentStock: number; openingBalance: number; closingBalance: number; totalIn: number; totalOut: number; truncated: boolean; rows: ApiIngredientLedgerRow[] }
export function getIngredientLedger(token: string, id: string, range: { from?: string; to?: string } = {}) {
  const q = new URLSearchParams(); if (range.from) q.set('from', range.from); if (range.to) q.set('to', range.to)
  return apiRequest<ApiIngredientLedger>(`/api/ingredients/${enc(id)}/ledger${q.size ? `?${q}` : ''}`, undefined, token)
}
export function setIngredientUnit(token: string, id: string, input: { kind: IngredientUnitKindName; packName?: string | null; packSize?: number | null }) { return apiRequest<ApiIngredient>(`/api/ingredients/${enc(id)}/unit`, put(input), token) }
export type RecipeLine = { ingredientId: string; ingredientName: string; unit: string; quantity: number; unitCost: number; lineCost: number }
export type Recipe = { productId: string; lines: RecipeLine[]; totalCost: number }
export type DrinkCost = { productId: string; name: string; salePrice: number; lines: RecipeLine[]; totalCost: number }
export function getDrinkCosts(token: string) { return apiRequest<DrinkCost[]>('/api/recipes/costs', undefined, token) }
export function getRecipe(token: string, productId: string) { return apiRequest<Recipe>(`/api/products/${enc(productId)}/recipe`, undefined, token) }
export function setRecipeLine(token: string, productId: string, ingredientId: string, quantity: number) { return apiRequest<Recipe>(`/api/products/${enc(productId)}/recipe/${enc(ingredientId)}`, put({ quantity }), token) }
export function removeRecipeLine(token: string, productId: string, ingredientId: string) { return apiRequest<Recipe>(`/api/products/${enc(productId)}/recipe/${enc(ingredientId)}`, { method: 'DELETE' }, token) }
