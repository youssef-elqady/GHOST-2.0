import { apiRequest } from '@/lib/ghost-api'

/** Profit and margin reads (GET /api/reports/profit, /api/reports/margins). Read-only analytics. */

export type ProfitStatement = {
  grossRevenue: number
  refunds: number
  netRevenue: number
  gamingRevenue: number
  productRevenue: number
  discounts: number
  productCost: number
  /** Cost of goods a refund put back on the shelf in the period. Already taken out of grossProfit: do not subtract again. */
  returnedToStockCost: number
  /** What customers still owe on unpaid invoices. Outside revenue and outside profit until it is collected. */
  outstandingDebt: number
  grossProfit: number
  operatingExpenses: number
  netProfit: number
  netMarginPercent: number
  withdrawals: number
  stockPurchases: number
  /** Staff consumption: its own revenue line at the staff price, with the cost of the goods it took. */
  staffRevenue: number
  staffCost: number
  /** Invoices alone (play time + products). Staff consumption is never folded into it. */
  invoicesRevenue: number
  /** False when products were sold but nothing was ever priced in, so a margin is unknown rather than 100%. */
  productCostKnown: boolean
}

export type ExpenseCategoryRow = { category: string; count: number; amount: number }

export type SpreadCategoryRow = { category: string; totalAmount: number; months: number; perMonth: number }

export type ProfitSpread = { categories: SpreadCategoryRow[]; allocatedForPeriod: number; spreadBillsCountedInPeriod: number; adjustedNetApprox: number }

export type StaffConsumptionRow = { staffUserId: string; staffName: string; productId: string; productName: string; quantity: number; amount: number; cost: number }

/**
 * One activity line of the statement: play time, films, drinks, products or staff consumption, with the revenue it earned
 * and the cost of what it sold. The server builds them from the statement's own sale scope, so they settle into the gross
 * and net profit printed under them to the piaster; the page never rebuilds them from a second report.
 */
export type ProfitActivityLine = { key: string; label: string; revenue: number; cost: number; profit: number }

export type ProfitReport = { from: string; to: string; statement: ProfitStatement; expensesByCategory: ExpenseCategoryRow[]; spread?: ProfitSpread | null; staffConsumptions?: StaffConsumptionRow[] | null; activityLines?: ProfitActivityLine[] | null }

export type MarginRow = {
  productId: string
  name: string
  category: string
  units: number
  /** Units taken by staff at the staff price. They are part of `units` (a sale), shown separately so they are visible. */
  staffUnits?: number
  revenue: number
  cost: number
  profit: number
  marginPercent: number
}

const range = (from: string, to: string) => `from=${encodeURIComponent(from)}&to=${encodeURIComponent(to)}`

export function getProfit(token: string, from: string, to: string) {
  return apiRequest<ProfitReport>(`/api/reports/profit?${range(from, to)}`, undefined, token)
}

export type ActivityProfitRow = { month: string; activity: string; revenue: number; directCost: number; grossProfit: number; marginPercent: number }

export function getProfitByActivity(token: string, from: string, to: string) {
  return apiRequest<ActivityProfitRow[]>(`/api/reports/profit-by-activity?${range(from, to)}`, undefined, token)
}

/**
 * Products sold per category, on the profit statement's own arithmetic: drinks + products add up to the statement's
 * product revenue and product cost exactly, which is what lets the page show one line per activity and still reach the
 * net profit printed under it.
 */
export type ProductCategorySalesRow = { category: string; units: number; revenue: number; cost: number }

export function getProductSalesByCategory(token: string, from: string, to: string) {
  return apiRequest<ProductCategorySalesRow[]>(`/api/reports/product-sales-by-category?${range(from, to)}`, undefined, token)
}

export function getMargins(token: string, from: string, to: string) {
  return apiRequest<MarginRow[]>(`/api/reports/margins?${range(from, to)}`, undefined, token)
}
