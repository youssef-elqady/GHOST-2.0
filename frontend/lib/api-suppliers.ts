import { withAttemptKey } from './attempt-key'
import { apiRequest } from '@/lib/ghost-api'

/** Supplier views over stock receipts (GET /api/suppliers*). Read-only: no writes, no migrations. */

export type SupplierRow = {
  key: string
  name: string
  isUnassigned: boolean
  receiptCount: number
  unitCount: number
  totalCost: number
  approvedCost: number
  pendingCost: number
  rejectedCost: number
  pendingCount: number
  rejectedCount: number
  firstReceivedAt: string | null
  lastReceivedAt: string | null
}

export type SupplierPage = {
  items: SupplierRow[]
  totalCount: number
  page: number
  pageSize: number
  totalCost: number
  totalUnitCount: number
  totalReceiptCount: number
}

export type SupplierProductRow = {
  productId: string
  productName: string
  unit: string
  quantity: number
  totalCost: number
  averageUnitCost: number
  minUnitCost: number
  maxUnitCost: number
  lastUnitCost: number
  lastReceivedAt: string
  receiptCount: number
}

export type SupplierReceiptLine = { productId: string; productName: string; unit: string; quantity: number; unitCost: number; lineTotal: number }

export type SupplierReceiptRow = {
  id: string
  receivedAt: string
  invoiceReference: string | null
  status: string
  totalCost: number
  shiftId: string
  receivedByName: string | null
  notes: string | null
  lines: SupplierReceiptLine[]
}

export type SupplierDetail = {
  key: string
  name: string
  isUnassigned: boolean
  receiptCount: number
  unitCount: number
  totalCost: number
  approvedCost: number
  pendingCost: number
  rejectedCost: number
  pendingCount: number
  rejectedCount: number
  firstReceivedAt: string | null
  lastReceivedAt: string | null
  products: SupplierProductRow[]
  receipts: SupplierReceiptRow[]
  page: number
  pageSize: number
}

function query(params: Record<string, string | number | undefined>) {
  const p = new URLSearchParams()
  for (const [k, v] of Object.entries(params)) if (v !== undefined && v !== '') p.set(k, String(v))
  return p.size ? `?${p}` : ''
}

export function getSuppliers(token: string, q: { search?: string; from?: string; to?: string; page?: number; pageSize?: number } = {}) {
  return apiRequest<SupplierPage>(`/api/suppliers${query(q)}`, undefined, token)
}

/** Names already used on receipts, most recent first. Staff use this for the intake picker. */
export function getSupplierNames(token: string, search?: string) {
  return apiRequest<string[]>(`/api/suppliers/names${query({ search })}`, undefined, token)
}

export function getSupplierDetail(token: string, name: string, q: { from?: string; to?: string; page?: number; pageSize?: number } = {}) {
  return apiRequest<SupplierDetail>(`/api/suppliers/detail${query({ name, ...q })}`, undefined, token)
}

/** URL-safe, stable route key for a supplier name. `u` stands for "no supplier recorded". */
export function supplierSlug(name: string): string {
  if (!name.trim()) return 'u'
  const bytes = new TextEncoder().encode(name.trim())
  let binary = ''
  for (const b of bytes) binary += String.fromCharCode(b)
  return `s-${btoa(binary).replace(/\+/g, '-').replace(/\//g, '_').replace(/=+$/, '')}`
}

export function slugToSupplierName(slug: string): string {
  if (!slug || slug === 'u') return ''
  try {
    const base64 = slug.replace(/^s-/, '').replace(/-/g, '+').replace(/_/g, '/')
    const binary = atob(base64)
    const bytes = Uint8Array.from(binary, (c) => c.charCodeAt(0))
    return new TextDecoder().decode(bytes)
  } catch {
    return ''
  }
}

/** Supplier money: balance due, payments and their reversals (GET/POST /api/supplier-payments). Admin only. */

export type SupplierBalanceRow = {
  name: string
  purchasedOnCredit: number
  paid: number
  balance: number
  creditReceiptCount: number
  paymentCount: number
  lastPaymentAt: string | null
}

export type SupplierBalancePage = {
  items: SupplierBalanceRow[]
  totalBalance: number
  totalPurchasedOnCredit: number
  totalPaid: number
}

export type SupplierPaymentRow = {
  id: string
  paidAt: string
  amount: number
  source: 'Drawer' | 'Outside' | 'Treasury'
  shiftId: string | null
  receiptId: string | null
  note: string | null
  createdByName: string | null
  isReversal: boolean
}

export type SupplierAccount = { summary: SupplierBalanceRow; payments: SupplierPaymentRow[] }

export function getSupplierBalances(token: string) {
  return apiRequest<SupplierBalancePage>('/api/supplier-payments/balances', undefined, token)
}

export function getSupplierAccount(token: string, name: string) {
  return apiRequest<SupplierAccount>(`/api/supplier-payments/account?name=${encodeURIComponent(name)}`, undefined, token)
}

export function recordSupplierPayment(
  token: string,
  input: { supplierName: string; amount: number; paidAt: string; source: 'Drawer' | 'Outside' | 'Treasury'; note?: string | null },
) {
  return withAttemptKey('supplier-payment', input, (key) => apiRequest<{ paymentId: string; supplierName: string; amount: number; supplierBalanceAfter: number }>(
    '/api/supplier-payments',
    { method: 'POST', body: JSON.stringify({ ...input, idempotencyKey: key }) },
    token,
  ))
}

export function reverseSupplierPayment(token: string, id: string, reason: string) {
  return apiRequest<unknown>(`/api/supplier-payments/${encodeURIComponent(id)}/reverse`, { method: 'POST', body: JSON.stringify({ reason }) }, token)
}
