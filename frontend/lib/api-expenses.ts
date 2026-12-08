import { withAttemptKey } from './attempt-key.ts'
import { apiRequest, newIdempotencyKey } from './ghost-api.ts'

/** Expenses under a named heading and staff salaries (GET/POST /api/expenses, /api/salaries). Admin only. */

export type MoneySource = 'Drawer' | 'Outside' | 'Treasury'

export type ExpenseRow = {
  id: string
  paidAt: string
  category: string
  amount: number
  source: MoneySource
  staffUserId: string | null
  staffName: string | null
  note: string | null
  isReversal: boolean
}

export type ExpenseCategoryRow = { category: string; count: number; amount: number }

export type ExpensePage = {
  items: ExpenseRow[]
  byCategory: ExpenseCategoryRow[]
  total: number
  drawerTotal: number
  outsideTotal: number
}

export type SalaryRow = {
  /** Null for a person on the worker cards with no staff account of their own. */
  staffUserId: string | null
  /** The worker card the row came from, when there is one. */
  workerId: string | null
  name: string
  /** The salary the person is on, shown as it is. */
  monthlyAmount: number
  /** What they have actually earned in the worked part of the month (salary / 30 x shifts worked). */
  due: number
  paid: number
  advances: number
  /** due - paid - advances. Never the full month minus them. */
  remaining: number
}

export type SalaryPage = {
  from: string
  to: string
  items: SalaryRow[]
  totalMonthly: number
  totalDue: number
  totalPaid: number
  totalRemaining: number
}

const range = (from: string, to: string) => `from=${encodeURIComponent(from)}&to=${encodeURIComponent(to)}`

export function getExpenses(token: string, from: string, to: string) {
  return apiRequest<ExpensePage>(`/api/expenses?${range(from, to)}`, undefined, token)
}

export function getExpenseCategories(token: string) {
  return apiRequest<string[]>('/api/expenses/categories', undefined, token)
}

export function recordExpense(
  token: string,
  input: { category: string; amount: number; paidAt: string; source: MoneySource; staffUserId?: string | null; note?: string | null; coveredMonths?: number },
) {
  return withAttemptKey('expense', input, (key) => apiRequest<{ expenseId: string; category: string; amount: number; source: string; shiftId: string | null; cashTransactionId: string | null }>(
    '/api/expenses',
    { method: 'POST', body: JSON.stringify({ ...input, idempotencyKey: key }) },
    token,
  ))
}

export function reverseExpense(token: string, id: string, reason: string) {
  return apiRequest<unknown>(`/api/expenses/${encodeURIComponent(id)}/reverse`, { method: 'POST', body: JSON.stringify({ reason }) }, token)
}

export function getSalaries(token: string, month: string) {
  return apiRequest<SalaryPage>(`/api/salaries?month=${encodeURIComponent(month)}`, undefined, token)
}

export function setSalary(token: string, staffUserId: string, monthlyAmount: number, effectiveFrom: string) {
  return apiRequest<{ id: string }>(
    `/api/salaries/${encodeURIComponent(staffUserId)}`,
    { method: 'PUT', body: JSON.stringify({ monthlyAmount, effectiveFrom }) },
    token,
  )
}

export type ConsumptionRow = {
  id: string
  takenAt: string
  staffUserId: string
  staffName: string
  productName: string
  quantity: number
  unitPrice: number
  amount: number
  isReversal: boolean
  /** What the drink cost the shop for the whole line (Admin only). No per-ingredient detail. */
  cost: number
}

export type ConsumptionPage = { items: ConsumptionRow[]; total: number; totalCost: number }

export function getConsumptions(token: string, from: string, to: string) {
  return apiRequest<ConsumptionPage>(`/api/staff-consumptions?${range(from, to)}`, undefined, token)
}

export function recordConsumption(token: string, input: { productId: string; quantity: number; staffUserId?: string | null; note?: string | null; idempotencyKey?: string }) {
  // One key per take (reviewer #2, 4 Dec 2026): a double tap, or a retry after a timeout, returns the first row instead of
  // charging the person twice and taking the stock twice. The key is stable for the same take and dropped once it is over.
  const { idempotencyKey, ...take } = input
  if (idempotencyKey) return postConsumption(token, take, idempotencyKey)
  return withAttemptKey('staff-consumption', take, (key) => postConsumption(token, take, key))
}

function postConsumption(token: string, take: { productId: string; quantity: number; staffUserId?: string | null; note?: string | null }, idempotencyKey: string) {
  return apiRequest<{ id: string; amount: number; unitPrice: number; stockAfter: number }>(
    '/api/staff-consumptions',
    { method: 'POST', body: JSON.stringify({ ...take, idempotencyKey }) },
    token,
  )
}

export function reverseConsumption(token: string, id: string, reason: string) {
  return apiRequest<unknown>(`/api/staff-consumptions/${encodeURIComponent(id)}/reverse`, { method: 'POST', body: JSON.stringify({ reason }) }, token)
}
