import { apiRequest } from '@/lib/ghost-api'

/*
 * Attendance on a fixed day rate (owner, 4 Dec 2026). The card belongs to the venue day and only exists while a shift is
 * open; it stays on the screen until every day-rate worker is answered. Present counts the day at the rate in force that
 * day; absent is recorded and adds nothing.
 */
const enc = encodeURIComponent
const json = (v: unknown): RequestInit => ({ method: 'POST', body: JSON.stringify(v) })
const put = (v: unknown): RequestInit => ({ method: 'PUT', body: JSON.stringify(v) })

export type WorkerAttendanceStatus = 'Present' | 'Absent' | 'NotAnswered'
/** The card asks who came. It carries no wage: pay figures are the Admin's and stay on the workers money screen. */
export type WorkerAttendanceRow = { workerId: string; name: string; status: WorkerAttendanceStatus; answeredByName: string | null; answeredAt: string | null }
export type WorkerAttendanceDay = { day: string; shiftOpen: boolean; available: boolean; unanswered: number; rows: WorkerAttendanceRow[] }

/** Admin only: the day rate in force per person. The card a cashier reads carries no wage, so the Admin reads it apart. */
export type WorkerAttendanceRate = { workerId: string; dailyRate: number }
export function getAttendanceRates(token: string, day?: string) {
  return apiRequest<WorkerAttendanceRate[]>(`/api/worker-attendance/rates${day ? `?day=${enc(day)}` : ''}`, undefined, token)
}

export function getAttendanceDay(token: string, day?: string) {
  return apiRequest<WorkerAttendanceDay>(`/api/worker-attendance/day${day ? `?day=${enc(day)}` : ''}`, undefined, token)
}

/** حاضر or مجاش for one worker. Staff answer the current venue day; the admin may also fill in an earlier one. */
export function answerAttendance(token: string, workerId: string, input: { status: 'Present' | 'Absent'; day?: string }) {
  return apiRequest<WorkerAttendanceRow>(`/api/worker-attendance/${enc(workerId)}`, json(input), token)
}

/** Admin only: moves a wrong day's answer to the day it belongs to. One shift records one day, so there is no second row. */
export function moveAttendance(token: string, workerId: string, input: { fromDay: string; toDay: string; reason?: string }) {
  return apiRequest<WorkerAttendanceRow>(`/api/worker-attendance/${enc(workerId)}/move`, json(input), token)
}

/** Admin only. The rate starts on a date; a day already earned keeps the rate it was earned at. */
export function setWorkerDayRate(token: string, workerId: string, input: { dailyRate: number; effectiveFrom: string }) {
  return apiRequest<unknown>(`/api/workers/${enc(workerId)}/day-rate`, put(input), token)
}

/**
 * Admin only. Ends the rate on a date: that day is still paid at the rate and the days after it are not, so a monthly
 * salary set afterwards is paid again. Nothing already earned changes.
 */
export function endWorkerDayRate(token: string, workerId: string, input: { endsOn: string }) {
  return apiRequest<unknown>(`/api/workers/${enc(workerId)}/day-rate/end`, put(input), token)
}
