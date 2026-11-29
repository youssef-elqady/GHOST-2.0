import { request, type ApiPaged } from '@/lib/ghost-api'

/** One audit row as the attendance screen shows it. Amounts are the ones recorded when the operation happened. */
export type AttendanceEvent = {
  id: string
  at: string
  userId: string | null
  userName: string | null
  actorType: string
  action: string
  kind: 'login' | 'logout' | 'shift-open' | 'shift-close' | 'sale' | 'refund' | 'print' | 'change' | string
  entityType: string
  entityId: string | null
  amount: number | null
  invoiceNumber: string | null
  note: string | null
}

export type StaffAttendance = {
  userId: string
  userName: string | null
  logins: number
  firstLoginAt: string | null
  lastLogoutAt: string | null
  shiftsOpened: number
  shiftsClosed: number
  invoices: number
  salesTotal: number
  refunds: number
  refundsTotal: number
  cashDifference: number
}

export type ShiftAttendance = {
  shiftId: string
  businessDayId: string
  staffUserId: string
  staffName: string | null
  status: 'Open' | 'Closed' | string
  openedAt: string
  closedAt: string | null
  openingCash: number
  actualCash: number | null
  cashDifference: number | null
  invoices: number
  salesTotal: number
}

export type AttendanceKindFilter = 'all' | 'auth' | 'shift' | 'sale' | 'change'

type Range = { from: string; to: string }

const rangeQuery = ({ from, to }: Range) =>
  new URLSearchParams({ from, to }).toString()

/** GET /api/attendance/timeline: audit events in [from, to), newest first. Admin only. */
export function getAttendanceTimeline(
  token: string,
  query: Range & { staffUserId?: string; kind?: AttendanceKindFilter; page?: number; pageSize?: number },
) {
  const params = new URLSearchParams({ from: query.from, to: query.to })
  if (query.staffUserId) params.set('staffUserId', query.staffUserId)
  if (query.kind && query.kind !== 'all') params.set('kind', query.kind)
  if (query.page) params.set('page', String(query.page))
  if (query.pageSize) params.set('pageSize', String(query.pageSize))
  return request<ApiPaged<AttendanceEvent>>(`/api/attendance/timeline?${params}`, undefined, token)
}

/** GET /api/attendance/staff: per staff totals for the range. */
export function getAttendanceStaff(token: string, range: Range) {
  return request<StaffAttendance[]>(`/api/attendance/staff?${rangeQuery(range)}`, undefined, token)
}

/** GET /api/attendance/shifts: per shift totals for the range. */
export function getAttendanceShifts(token: string, range: Range & { staffUserId?: string }) {
  const params = new URLSearchParams({ from: range.from, to: range.to })
  if (range.staffUserId) params.set('staffUserId', range.staffUserId)
  return request<ShiftAttendance[]>(`/api/attendance/shifts?${params}`, undefined, token)
}
