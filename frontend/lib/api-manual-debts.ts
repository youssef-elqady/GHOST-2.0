import { apiRequest } from '@/lib/ghost-api'

const enc = encodeURIComponent

export type ManualDebtRow = {
  id: string
  debtorName: string
  amount: number
  settledAmount: number
  remaining: number
  status: string
}

export function listManualDebts(token: string, includeHidden = false) {
  return apiRequest<ManualDebtRow[]>(`/api/manual-debts${includeHidden ? '?includeHidden=true' : ''}`, undefined, token)
}
export function recordManualDebt(token: string, input: { debtorName: string; amount: number; reason: string; customerId?: string | null; workerId?: string | null; idempotencyKey?: string }) {
  return apiRequest<ManualDebtRow>('/api/manual-debts', { method: 'POST', body: JSON.stringify(input) }, token)
}
export function settleManualDebt(token: string, id: string, input: { amount: number; note?: string; idempotencyKey: string }) {
  return apiRequest<ManualDebtRow>(`/api/manual-debts/${enc(id)}/settle`, { method: 'POST', body: JSON.stringify(input) }, token)
}
export function reverseManualDebt(token: string, id: string, reason: string) {
  return apiRequest<ManualDebtRow>(`/api/manual-debts/${enc(id)}/reverse`, { method: 'POST', body: JSON.stringify({ reason }) }, token)
}
export function hideManualDebt(token: string, id: string) {
  return apiRequest<ManualDebtRow>(`/api/manual-debts/${enc(id)}/hide`, { method: 'POST', body: JSON.stringify({}) }, token)
}
