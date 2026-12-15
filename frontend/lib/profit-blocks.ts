/**
 * The profit page reads as one line per activity (owner, 8 Dec 2026: "مش عاجباني حاسسها تتوه صاحب المكان"). This module is
 * the arithmetic behind those lines, kept out of the component so it can be tested without a browser.
 *
 * The rule that makes the page trustworthy: the activity lines have to add up to the statement printed under them. They do
 * because the server splits the products on the statement's own basis (/api/reports/product-sales-by-category), so
 * drinks + products = the statement's product revenue and product cost exactly, and play time is the statement's gaming
 * revenue, which carries no cost of goods.
 */

import { sectionOf, type SectionId } from './categories.ts'
import { sumMoney } from './money-sum.ts'

/** The POS sections that are drinks. Everything else sold is a product on its own line (sweets, snacks, extras). */
const DRINK_SECTIONS: SectionId[] = ['fresh', 'smoothie', 'mojito', 'shake', 'cold', 'hot', 'ready']

export type CategorySales = { category: string; units: number; revenue: number; cost: number }

export type Totals = { units: number; revenue: number; cost: number; profit: number }

export const emptyTotals: Totals = { units: 0, revenue: 0, cost: 0, profit: 0 }

export const isDrink = (row: CategorySales) => DRINK_SECTIONS.includes(sectionOf(row.category))

/** Units, revenue, cost and profit of a set of category lines, summed in piasters so the total matches its own rows. */
export function totalsOf(rows: CategorySales[]): Totals {
  const revenue = sumMoney(rows.map((r) => r.revenue))
  const cost = sumMoney(rows.map((r) => r.cost))
  return { units: sumMoney(rows.map((r) => r.units)), revenue, cost, profit: sumMoney([revenue, -cost]) }
}

/**
 * A margin only when there is a profit to divide (owner, 8 Dec 2026): -1162% is not a number anyone can use, and a loss
 * reads as a loss on the profit itself. Null means "not shown", never zero.
 */
export function marginOf(revenue: number, profit: number): number | null {
  if (!(revenue > 0) || !(profit > 0)) return null
  return Math.round((profit / revenue) * 1000) / 10
}

export type ActivityLine = {
  key: 'gaming' | 'drinks' | 'products'
  label: string
  totals: Totals
  /** Null when the line has no cost of goods to measure against, or no profit. */
  marginPercent: number | null
  href: string
}

export type ActivityInput = {
  /** Play time on the period's invoices, from the profit statement. No cost of goods, so its profit is its revenue. */
  gamingRevenue: number
  categories: CategorySales[]
}

/**
 * The three activity lines, in the order the owner reads them: play time first (the biggest thing in the venue), then
 * drinks, then everything else sold. A line with nothing in it on this period is left out, so a quiet day does not print
 * three empty rows.
 */
export function activityLines(input: ActivityInput): ActivityLine[] {
  const drinks = totalsOf(input.categories.filter(isDrink))
  const products = totalsOf(input.categories.filter((row) => !isDrink(row)))
  const gaming = sumMoney([input.gamingRevenue])

  const lines: ActivityLine[] = [
    { key: 'gaming', label: 'وقت اللعب', totals: { units: 0, revenue: gaming, cost: 0, profit: gaming }, marginPercent: null, href: '/admin/sessions' },
    { key: 'drinks', label: 'المشروبات', totals: drinks, marginPercent: marginOf(drinks.revenue, drinks.profit), href: '/admin/products' },
    { key: 'products', label: 'المنتجات', totals: products, marginPercent: marginOf(products.revenue, products.profit), href: '/admin/products' },
  ]
  return lines.filter((line) => line.totals.revenue !== 0 || line.totals.cost !== 0)
}

export type StatementLines = {
  /** Revenue of every activity line, before refunds. */
  revenue: number
  /** Cost of the goods those lines sold. */
  cost: number
  /** Revenue − cost, before the discount, the refunds and the expenses. */
  activityProfit: number
  /**
   * What the admin gave away on these invoices. The activity lines are the prices before it (that is what the item
   * rows carry), the invoice total is after it, so it comes off once here - exactly as the server's statement does it
   * (ProfitMath: gross revenue is the invoice total, the discount is its own field). Without this row the page's gross
   * profit is higher than the server's by the discount (15 Dec 2026).
   */
  discount: number
  refunds: number
  returnedToStockCost: number
  /** What the activity lines add up to once the period's refunds and returned goods are settled: the statement's gross profit. */
  grossProfit: number
  expenses: number
  netProfit: number
  /** True when the activity lines reach the server's own gross profit to the piaster. A screen must not print a total it cannot reach. */
  reconciles: boolean
}

/**
 * Settles the activity lines into the statement. The discount comes off once (the lines carry the prices before it),
 * refunds come off once (the lines keep the refunded invoices in, exactly as the statement does), goods a refund put
 * back on the shelf come back on, and the operating expenses come off last.
 */
export function settleStatement(lines: ActivityLine[], input: { discount: number; refunds: number; returnedToStockCost: number; expenses: number; serverGrossProfit: number; serverNetProfit: number }): StatementLines {
  const revenue = sumMoney(lines.map((line) => line.totals.revenue))
  const cost = sumMoney(lines.map((line) => line.totals.cost))
  const activityProfit = sumMoney([revenue, -cost])
  const grossProfit = sumMoney([activityProfit, -input.discount, -input.refunds, input.returnedToStockCost])
  const netProfit = sumMoney([grossProfit, -input.expenses])
  return {
    revenue,
    cost,
    activityProfit,
    discount: sumMoney([input.discount]),
    refunds: sumMoney([input.refunds]),
    returnedToStockCost: sumMoney([input.returnedToStockCost]),
    grossProfit,
    expenses: sumMoney([input.expenses]),
    netProfit,
    // Two piasters of slack: every figure is a two-decimal money value, so a difference larger than that is a real one.
    reconciles: Math.abs(grossProfit - input.serverGrossProfit) <= 0.01 && Math.abs(netProfit - input.serverNetProfit) <= 0.01,
  }
}
