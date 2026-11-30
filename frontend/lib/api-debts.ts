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
