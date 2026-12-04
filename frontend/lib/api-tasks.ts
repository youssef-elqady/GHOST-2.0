import { formatDay, dayInstant, VENUE_TZ } from './dates.ts'
import { apiRequest } from '@/lib/ghost-api'

/** Jobs the Admin gives to staff (GET/POST /api/staff-tasks). No money in here. */

export type TaskStatus = 'Open' | 'Done' | 'Cancelled'

export type TaskRow = {
  id: string
  assignedToId: string
  assignedToName: string
  title: string
  details: string | null
  dueDate: string | null
  status: TaskStatus
  createdAt: string
  closedAt: string | null
  doneNote: string | null
}

export const TASK_STATUS_AR: Record<TaskStatus, string> = { Open: 'مفتوحة', Done: 'تمت', Cancelled: 'ملغاة' }

export function listTasks(token: string, status?: TaskStatus) {
  return apiRequest<TaskRow[]>(`/api/staff-tasks${status ? `?status=${status}` : ''}`, undefined, token)
}

export function createTask(token: string, body: { staffUserId: string; title: string; details: string | null; dueDate: string | null }) {
  return apiRequest<{ id: string }>('/api/staff-tasks', { method: 'POST', body: JSON.stringify(body) }, token)
}

export function markTaskDone(token: string, id: string, note: string | null) {
  return apiRequest<void>(`/api/staff-tasks/${id}/done`, { method: 'POST', body: JSON.stringify({ note }) }, token)
}

export function cancelTask(token: string, id: string) {
  return apiRequest<void>(`/api/staff-tasks/${id}/cancel`, { method: 'POST' }, token)
}

/** "اليوم" / "غدًا" / the date, and whether the day has passed. */
// One date shape for the whole product (owner, 4 Dec 2026): a numeric day/month/year reorders under bidi and reads
// year-first in an Arabic cell, so a due date is printed as "3 ديسمبر 2026".
const fmt = (d: string) => formatDay(dayInstant(d.slice(0, 10)), VENUE_TZ)
export function dueLabel(due: string | null): { text: string; late: boolean } | null {
  if (!due) return null
  const now = new Date()
  const today = `${now.getFullYear()}-${String(now.getMonth() + 1).padStart(2, '0')}-${String(now.getDate()).padStart(2, '0')}`
  if (due === today) return { text: 'اليوم', late: false }
  if (due < today) return { text: `متأخرة منذ ${fmt(due)}`, late: true }
  return { text: fmt(due), late: false }
}
