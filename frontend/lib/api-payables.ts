import { apiRequest, newIdempotencyKey } from './ghost-api.ts'

/** What the venue owes the admin for expenses he paid from his own pocket (GET/POST /api/admin-payables). Admin only. */

export type AdminPayableRow = {
  id: string
  incurredAt: string
  /** What he paid for: the expense note, or its heading when he typed none. */
  reason: string
  amount: number
  settled: number
  remaining: number
  expenseEntryId: string | null
  payerId: string
  payerName: string
  /** The expense behind it was reversed, so the venue no longer owes it. */
  isCancelled: boolean
}

export type AdminPayableSettlementRow = {
  id: string
  payableId: string
  paidAt: string
  amount: number
  /** The drawer movement, when the repayment went out while a shift was open. */
  cashTransactionId: string | null
  /** The treasury draw, when it came off a closed shift after hours. */
  drawId: string | null
}

export type AdminPayablePersonRow = { payerId: string; payerName: string; paid: number; settled: number; remaining: number }

export type AdminPayablePage = {
  items: AdminPayableRow[]
  settlements: AdminPayableSettlementRow[]
  people: AdminPayablePersonRow[]
  totalPaid: number
  totalSettled: number
  totalRemaining: number
  /** What the treasury holds right now: a repayment cannot be bigger than this. */
  treasuryPool: number
  /** Why the treasury figure is unavailable, when it is (for example two open shifts). */
  treasuryBlocked: string | null
}

export type SettleAdminPayableResult = {
  payableId: string
  settlementId: string
  amount: number
  settled: number
  remaining: number
  cashTransactionId: string | null
  drawId: string | null
}

export function getAdminPayables(token: string) {
  return apiRequest<AdminPayablePage>('/api/admin-payables', undefined, token)
}

/**
 * Repaying him out of the treasury. The key is made once per tap: a double tap, or a retry after a timeout, returns the
 * repayment that already happened instead of paying him twice.
 */
export function settleAdminPayable(
  token: string,
  payableId: string,
  amount: number,
  note: string | null | undefined,
  idempotencyKey?: string,
) {
  return apiRequest<SettleAdminPayableResult>(
    `/api/admin-payables/${encodeURIComponent(payableId)}/settle`,
    { method: 'POST', body: JSON.stringify({ amount, note: note?.trim() || null, idempotencyKey: idempotencyKey ?? newIdempotencyKey() }) },
    token,
  )
}
