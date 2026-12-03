import { apiRequest } from '@/lib/ghost-api'

/** The debtors ledger (admin only). Staff never reach these endpoints. */
export type DebtRow = { saleId: string; invoiceNumber: string; customerName: string; amount: number; paid: number; remaining: number; createdAt: string; status: 'Open' | 'Partial' | 'Settled' | string; shiftId?: string; cashierName?: string | null }
export type DebtSummary = { items: DebtRow[]; totalOutstanding: number; openCount: number }
export type DebtPaymentRow = { id: string; amount: number; createdAt: string; note: string | null }
export type DebtDetail = { debt: DebtRow; payments: DebtPaymentRow[] }

const q = (v: Record<string, string | undefined>) => {
  const p = new URLSearchParams()
  for (const [k, x] of Object.entries(v)) if (x) p.set(k, x)
  const s = p.toString()
  return s ? `?${s}` : ''
}

export function getDebts(token: string, filter: { status?: string; search?: string } = {}) { return apiRequest<DebtSummary>(`/api/debts${q(filter)}`, undefined, token) }
export function getDebt(token: string, saleId: string) { return apiRequest<DebtDetail>(`/api/debts/${encodeURIComponent(saleId)}`, undefined, token) }
/** idempotencyKey is made once per attempt and reused on retry, so a double tap never records the payment twice. */
export function recordDebtPayment(token: string, saleId: string, input: { amount: number; note?: string; idempotencyKey: string }) {
  return apiRequest<DebtRow>(`/api/debts/${encodeURIComponent(saleId)}/payments`, { method: 'POST', body: JSON.stringify(input) }, token)
}

/** One place a person owes from: an invoice, or a debt the admin wrote by hand. */
export type DebtSourceRow = { kind: 'Invoice' | 'Manual' | string; id: string; label: string; at: string; amount: number; paid: number; remaining: number }
/** One person and everything they owe, with the breakdown under the total (owner, 3 Dec 23:36). */
export type PersonDebtRow = { key: string; name: string; total: number; paid: number; remaining: number; sources: DebtSourceRow[] }
export type PersonDebtPaymentResult = { key: string; paid: number; remaining: number; sources: DebtSourceRow[]; replay: boolean }

export function getDebtPeople(token: string, search?: string) {
  return apiRequest<PersonDebtRow[]>(`/api/debts/people${q({ search: search?.trim() || undefined })}`, undefined, token)
}

/** Paying a person, not a row: the amount clears their oldest source first, and every source keeps its own history. */
export function payPersonDebt(token: string, input: { key: string; amount: number; note?: string; idempotencyKey: string; expectedRemaining?: number }) {
  return apiRequest<PersonDebtPaymentResult>('/api/debts/people/payments', { method: 'POST', body: JSON.stringify(input) }, token)
}
