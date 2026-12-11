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

export type PersonTakeLine = {
  debtId: string
  reason: string
  amount: number
  paid: number
  remaining: number
  takenAt: string
  status: string
  shiftId: string | null
  items: string[]
}

export type PersonTakesDetail = {
  customerId: string
  name: string
  total: number
  paid: number
  remaining: number
  lines: PersonTakeLine[]
}

/** Everything one name took - cash and goods - with what was paid. The owner's children are not staff: this is their record. */
export function getPersonTakes(token: string, customerId: string) {
  return apiRequest<PersonTakesDetail>(`/api/manual-debts/people/${enc(customerId)}`, undefined, token)
}

export type PersonTakeResult = { debtId: string; name: string; amount: number; consumptionId: string | null }

/** Cash taken out of the open drawer and recorded on the person's name. */
export function recordCashTake(token: string, input: { customerId?: string | null; name?: string; amount: number; note?: string; idempotencyKey: string }) {
  return apiRequest<PersonTakeResult>('/api/person-takes/cash', { method: 'POST', body: JSON.stringify(input) }, token)
}

/** Goods taken off the shelf, charged to the person's name at the shelf price. */
export function recordGoodsTake(token: string, input: { customerId?: string | null; name?: string; productId: string; quantity: number; note?: string; idempotencyKey: string }) {
  return apiRequest<PersonTakeResult>('/api/person-takes/goods', { method: 'POST', body: JSON.stringify(input) }, token)
}
