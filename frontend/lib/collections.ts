import { sumMoney } from './money-sum.ts'

export type CollectionShift = {
  status: string
  openingCash: number
  salesCash: number
  debtPayments?: number
  expenses: number
  withdrawals: number
  stockPurchases: number
  supplierPayments?: number
  refunds: number
  expectedCash: number
  actualCash: number | null
}

export type CollectionSummary = {
  collected: number
  salesCash: number
  debtPayments: number
  outs: { key: 'withdrawals' | 'expenses' | 'supplierPayments' | 'stockPurchases' | 'refunds'; amount: number }[]
  totalOut: number
  net: number
  openDrawers: number
  openCount: number
}

/** Read-only cash flow for the shifts of a period. Opening cash is carried money, not income, so it is left out of "collected". */
export function summarizeCollections(shifts: CollectionShift[]): CollectionSummary {
  const salesCash = sumMoney(shifts.map((s) => s.salesCash))
  const debtPayments = sumMoney(shifts.map((s) => s.debtPayments ?? 0))
  const outs = ([
    ['withdrawals', shifts.map((s) => s.withdrawals)],
    ['expenses', shifts.map((s) => s.expenses)],
    ['supplierPayments', shifts.map((s) => s.supplierPayments ?? 0)],
    ['stockPurchases', shifts.map((s) => s.stockPurchases)],
    ['refunds', shifts.map((s) => s.refunds)],
  ] as const).map(([key, values]) => ({ key, amount: sumMoney(values) }))
  const collected = sumMoney([salesCash, debtPayments])
  const totalOut = sumMoney(outs.map((o) => o.amount))
  const open = shifts.filter((s) => s.status === 'Open')
  return { collected, salesCash, debtPayments, outs, totalOut, net: sumMoney([collected, -totalOut]), openDrawers: sumMoney(open.map((s) => s.expectedCash)), openCount: open.length }
}
