/**
 * What the venue owes him for money his own pocket paid (design 3, approved 11 Dec 2026).
 *
 * The payable is written beside the expense, so the screen never adds up money of its own: it shows what the server
 * recorded, what came back against it, and what is left. These helpers answer the one question the repay box needs -
 * how much can leave the treasury right now - and they are the only place that answers it, so the box, its button and
 * the message under it cannot disagree.
 */

const round2 = (value: number) => Math.round(value * 100) / 100

/** What is still owed on one payable, never below zero. */
export function owedOn(payable: { amount: number; settled: number }): number {
  return Math.max(0, round2(payable.amount - payable.settled))
}

/**
 * The most he can take back right now: what is still owed, capped by what the treasury actually holds. Repaying more
 * than the treasury holds is refused by the server, so the box offers only what will go through.
 */
export function repayableNow(remaining: number, treasuryPool: number): number {
  return Math.max(0, round2(Math.min(Math.max(0, remaining), Math.max(0, treasuryPool))))
}

/** A repayment the server will accept: above zero, at most two decimals, within what is owed and what the treasury holds. */
export function canRepay(amount: number, remaining: number, treasuryPool: number): boolean {
  if (!Number.isFinite(amount) || amount <= 0) return false
  if (Math.round(amount * 100) !== amount * 100) return false
  return amount <= repayableNow(remaining, treasuryPool) + 1e-9
}

/** The running totals of the whole list: paid, repaid, left. Cancelled payables count for nothing. */
export function payableTotals(items: { amount: number; settled: number; isCancelled: boolean }[]) {
  const live = items.filter((i) => !i.isCancelled)
  const paid = round2(live.reduce((sum, i) => sum + i.amount, 0))
  const settled = round2(live.reduce((sum, i) => sum + i.settled, 0))
  return { paid, settled, remaining: round2(paid - settled) }
}
