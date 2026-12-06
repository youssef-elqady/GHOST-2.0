import { sumMoney } from './money-sum.ts'

export type CollectionShift = {
  status: string
  /** When the shift opened. The rows come oldest-first from the API; this makes the newest count findable without relying on it. */
  openedAt?: string
  openingCash: number
  salesCash: number
  debtPayments?: number
  /** Cash taken out of this shift's drawer after it closed (TreasuryDrawParts taken after the close). */
  drawnAfterClose?: number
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
  /**
   * What the drawer really holds at the end of the period: the newest count, less the cash the owner took out of it
   * after that shift closed. Not what should have been there, and not a sum of every count (see below).
   */
  inDrawer: number
  /** Counted less than expected, taken as a debt on whoever opened the shift. Never counted as cash. */
  shortage: number
  surplus: number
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
  // A closed shift's drawer is what was counted, never what should have been there: the difference is either a debt
  // on the opener (shortage) or money in the drawer (surplus), and only the counted cash is real.
  //
  // The venue has one drawer and every shift opens with exactly what the previous one closed with, so each count already
  // contains the cash carried in. Adding the counts together counts that cash once per shift (map D2: 500 then 800 is
  // 800 in the drawer, not 1300). What the drawer holds is the newest count, less what left it after that shift closed -
  // the same figure the treasury pool reports through CashInDrawerNowAsync.
  const ordered = shifts.every((s) => s.openedAt) ? [...shifts].sort((a, b) => a.openedAt!.localeCompare(b.openedAt!)) : shifts
  const closed = ordered.filter((s) => s.status !== 'Open' && s.actualCash !== null)
  const newest = closed[closed.length - 1]
  const inDrawer = newest ? Math.max(0, sumMoney([newest.actualCash ?? 0, -(newest.drawnAfterClose ?? 0)])) : 0
  const shortage = sumMoney(closed.map((s) => Math.max(0, s.expectedCash - (s.actualCash ?? 0))))
  const surplus = sumMoney(closed.map((s) => Math.max(0, (s.actualCash ?? 0) - s.expectedCash)))
  return {
    collected, salesCash, debtPayments, outs, totalOut,
    net: sumMoney([collected, -totalOut]),
    inDrawer, shortage, surplus,
    openDrawers: sumMoney(open.map((s) => s.expectedCash)), openCount: open.length,
  }
}

export type PeriodGranularity = 'month' | 'quarter' | 'half'

export type CollectionPeriod = {
  key: string
  label: string
  collected: number
  expenses: number
  withdrawals: number
  supplierPayments: number
  stockPurchases: number
  refunds: number
  net: number
  deltaVsPrevious: number | null
}

const MONTHS_AR = ['يناير', 'فبراير', 'مارس', 'أبريل', 'مايو', 'يونيو', 'يوليو', 'أغسطس', 'سبتمبر', 'أكتوبر', 'نوفمبر', 'ديسمبر']

/** Which bucket a shift belongs to, in the venue's timezone: 2026-11, 2026-Q4 or 2026-H2. */
export function periodKeyOf(openedAt: string, granularity: PeriodGranularity, timeZone: string): string {
  const parts = new Intl.DateTimeFormat('en-CA', { timeZone, year: 'numeric', month: '2-digit' }).formatToParts(new Date(openedAt))
  const year = parts.find((p) => p.type === 'year')!.value
  const month = Number(parts.find((p) => p.type === 'month')!.value)
  if (granularity === 'quarter') return `${year}-Q${Math.floor((month - 1) / 3) + 1}`
  if (granularity === 'half') return `${year}-H${month <= 6 ? 1 : 2}`
  return `${year}-${String(month).padStart(2, '0')}`
}

function periodLabel(key: string): string {
  const q = key.match(/^(\d{4})-Q([1-4])$/)
  if (q) return `الربع ${q[2]} · ${q[1]}`
  const h = key.match(/^(\d{4})-H([12])$/)
  if (h) return `النصف ${h[2] === '1' ? 'الأول' : 'الثاني'} · ${h[1]}`
  const m = key.match(/^(\d{4})-(\d{2})$/)
  if (m) return `${MONTHS_AR[Number(m[2]) - 1]} ${m[1]}`
  return key
}

/**
 * The period record he asked for: each month (or quarter / half-year) standalone with what came in,
 * each kind of out, the net, and how much the net moved against the period before it.
 * A shift is counted in the period it opened (venue timezone). Opening cash is carried money, never income.
 */
export function summarizeByPeriod(
  shifts: (CollectionShift & { openedAt: string })[],
  granularity: PeriodGranularity,
  timeZone: string
): CollectionPeriod[] {
  const buckets = new Map<string, CollectionShift[]>()
  for (const s of shifts) {
    const key = periodKeyOf(s.openedAt, granularity, timeZone)
    buckets.set(key, [...(buckets.get(key) ?? []), s])
  }
  const periods = [...buckets.entries()].sort((a, b) => a[0].localeCompare(b[0])).map(([key, list]) => {
    const c = summarizeCollections(list)
    const out = (k: string) => c.outs.find((o) => o.key === k)?.amount ?? 0
    return {
      key,
      label: periodLabel(key),
      collected: c.collected,
      expenses: out('expenses'),
      withdrawals: out('withdrawals'),
      supplierPayments: out('supplierPayments'),
      stockPurchases: out('stockPurchases'),
      refunds: out('refunds'),
      net: c.net,
      deltaVsPrevious: null as number | null,
    }
  })
  for (let i = 1; i < periods.length; i++) periods[i].deltaVsPrevious = sumMoney([periods[i].net, -periods[i - 1].net])
  return periods
}
