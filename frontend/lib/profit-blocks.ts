/**
 * The profit page reads as one line per activity (owner, 8 Dec 2026: "مش عاجباني حاسسها تتوه صاحب المكان"). This module
 * is the arithmetic behind those lines, kept out of the component so it can be tested without a browser.
 *
 * The lines themselves come from the server now (GET /api/reports/profit, `activityLines`): play time, films, drinks,
 * products and staff consumption, each with its revenue and its cost, built from one definition on the sale scope the
 * statement itself counts. The page lays them out and settles them into the statement - it does not rebuild them from a
 * second report, which is what used to let the lines miss the profit printed under them (15-21 Dec 2026).
 */

import { sumMoney } from './money-sum.ts'

export type Totals = { units: number; revenue: number; cost: number; profit: number }

export const emptyTotals: Totals = { units: 0, revenue: 0, cost: 0, profit: 0 }

/** One category of product sales, as the margins table groups it. Kept for the detail tables, never for the activity lines. */
export type CategorySales = { category: string; units: number; revenue: number; cost: number }

/** Units, revenue, cost and profit of a set of rows, summed in piasters so the total matches its own rows. */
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

/** One activity line as the server prints it: what the activity earned and what it cost, on the statement's own scope. */
export type ServerActivityLine = { key: string; label: string; revenue: number; cost: number; profit: number }

export type ActivityLine = {
  key: string
  label: string
  totals: Totals
  /** Null when the line has no cost of goods to measure against, or no profit. */
  marginPercent: number | null
  href: string
}

const LABELS: Record<string, string> = {
  play: 'وقت اللعب',
  films: 'الأفلام',
  drinks: 'المشروبات',
  products: 'المنتجات',
  staff: 'استهلاك الموظفين',
}

const HREFS: Record<string, string> = {
  play: '/admin/sessions',
  films: '/admin/sessions',
  drinks: '/admin/products',
  products: '/admin/products',
  staff: '/admin/employees',
}

/**
 * The activity lines the page prints, exactly as the server sent them and in its order (play time, films, drinks,
 * products, staff consumption). A line the server left out stays out, so a quiet day does not print five empty rows.
 */
export function activityLines(report: { activityLines?: ServerActivityLine[] | null }): ActivityLine[] {
  return (report.activityLines ?? []).map((line) => {
    const revenue = sumMoney([line.revenue])
    const cost = sumMoney([line.cost])
    const profit = sumMoney([revenue, -cost])
    return {
      key: line.key,
      label: LABELS[line.key] ?? line.label,
      totals: { units: 0, revenue, cost, profit },
      marginPercent: marginOf(revenue, profit),
      href: HREFS[line.key] ?? '/admin/products',
    }
  })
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
   * (ProfitMath: gross revenue is the invoice total, the discount is its own field).
   */
  discount: number
  refunds: number
  returnedToStockCost: number
  /** What the activity lines add up to once the period's refunds and returned goods are settled: the statement's gross profit. */
  grossProfit: number
  expenses: number
  netProfit: number
  /**
   * True when the activity lines reach the server's own gross profit to the piaster. A screen must not print a total it
   * cannot reach: this is the page's safety net, and on a normal run it is always true.
   */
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
