import type { ApiTreasuryPool } from './ghost-api.ts'

/**
 * Money the Admin brings into the treasury with no shift open (owner, 11 Dec 2026). A refund is recorded from the
 * invoice it pays back, so the form only takes a collected debt: purpose 1 of the owner's fixed list.
 */
export const CASH_IN_PURPOSE_DEBT_COLLECTION = 1

/** The treasury after the money goes in: what the Admin is about to hold, which is the figure the form leads with. */
export function poolAfter(poolTotal: number, amount: number): number {
  if (!Number.isFinite(amount) || amount <= 0) return poolTotal
  return poolTotal + amount
}

export type PoolBreakdown = { drawer: number; closedShifts: number; cashIns: number }

/**
 * What the pool is made of, the same three parts the backend adds up (TreasuryPoolCalculator): the open drawer, a
 * closed shift's cash nobody collected yet, and the money that came in outside a drawer. A refund cash-in is money
 * that already left the pool, so it counts against it, which is why its signed remainder is used and not its remainder.
 * The three parts add up to the pool total; the screen shows them as parts so the admin can see where the number comes
 * from instead of having to trust it.
 */
export function poolBreakdown(pool: ApiTreasuryPool | null | undefined): PoolBreakdown {
  const drawer = pool?.openDrawerCash ?? 0
  const closedShifts = (pool?.uncollectedClosedShifts ?? []).reduce((sum, c) => sum + c.uncollected, 0)
  const cashIns = (pool?.unspentCashIns ?? []).reduce((sum, c) => {
    const signed = typeof c.signedRemaining === 'number'
      ? c.signedRemaining
      : c.purpose === 2 ? -c.amount : c.remaining
    return sum + signed
  }, 0)
  return { drawer, closedShifts, cashIns }
}

export function cashInValid(amount: number): boolean {
  return Number.isFinite(amount) && amount > 0
}
