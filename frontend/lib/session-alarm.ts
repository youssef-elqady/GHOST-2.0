/**
 * Reminder alarms for timed sessions. A reminder only: it never ends a session and never touches billing.
 * Plans live in this browser's storage, so they are lost on another PC or after clearing browser data.
 * Time counts on the wall clock from the session start; pauses are not subtracted.
 */
export type AlarmPlan = { minutes: number; deviceName: string; acknowledged: boolean; createdAt?: number }
export type AlarmPlans = Record<string, AlarmPlan>
export type SessionLike = { id: string; startedAt: string; status: string }

export const ALARM_STORAGE_KEY = 'ghost.session-alarms.v1'
export const MAX_ALARM_MINUTES = 24 * 60

/** Whole minutes from 1 to 24h, or null for anything else (empty, zero, negative, fractions, text). Arabic digits are accepted. */
export function parseAlarmMinutes(raw: string): number | null {
  const ascii = raw.trim().replace(/[٠-٩]/g, (d) => String('٠١٢٣٤٥٦٧٨٩'.indexOf(d)))
  if (!/^\d{1,4}$/.test(ascii)) return null
  const n = Number(ascii)
  return n >= 1 && n <= MAX_ALARM_MINUTES ? n : null
}

export function loadPlans(storage: Pick<Storage, 'getItem'>): AlarmPlans {
  try {
    const parsed: unknown = JSON.parse(storage.getItem(ALARM_STORAGE_KEY) ?? '{}')
    if (!parsed || typeof parsed !== 'object' || Array.isArray(parsed)) return {}
    const out: AlarmPlans = {}
    for (const [id, v] of Object.entries(parsed as Record<string, unknown>)) {
      const p = v as Partial<AlarmPlan> | null
      if (p && typeof p.minutes === 'number' && p.minutes >= 1 && p.minutes <= MAX_ALARM_MINUTES && typeof p.deviceName === 'string') out[id] = { minutes: p.minutes, deviceName: p.deviceName, acknowledged: p.acknowledged === true, ...(typeof p.createdAt === 'number' ? { createdAt: p.createdAt } : {}) }
    }
    return out
  } catch { return {} }
}

export function savePlans(storage: Pick<Storage, 'setItem'>, plans: AlarmPlans) {
  try { storage.setItem(ALARM_STORAGE_KEY, JSON.stringify(plans)) } catch { /* storage full or blocked: the alarm just will not survive a reload */ }
}

export function endsAt(startedAt: string, minutes: number): number | null {
  const start = Date.parse(startedAt)
  return Number.isFinite(start) ? start + minutes * 60_000 : null
}

/** Milliseconds left, never below zero. Null when the start time is unreadable. */
export function remainingMs(startedAt: string, minutes: number, now: number): number | null {
  const end = endsAt(startedAt, minutes)
  return end === null ? null : Math.max(0, end - now)
}

/** Session ids whose time is up, the alarm was not acknowledged, and the session is still active. */
export function dueAlarms(plans: AlarmPlans, sessions: SessionLike[], now: number): string[] {
  return sessions.filter((s) => {
    const plan = plans[s.id]
    if (!plan || plan.acknowledged || s.status !== 'Active') return false
    const end = endsAt(s.startedAt, plan.minutes)
    return end !== null && now >= end
  }).map((s) => s.id)
}

export function acknowledge(plans: AlarmPlans, ids: string[]): AlarmPlans {
  const next: AlarmPlans = { ...plans }
  for (const id of ids) if (next[id]) next[id] = { ...next[id], acknowledged: true }
  return next
}

export const PRUNE_GRACE_MS = 10 * 60_000

/** Drops plans whose session is no longer active. A plan younger than the grace period is kept even if the
 *  session list has not caught up yet, so a just-started session never loses its reminder. */
export function prune(plans: AlarmPlans, activeIds: string[], now: number): AlarmPlans {
  const keep = new Set(activeIds)
  return Object.fromEntries(Object.entries(plans).filter(([id, p]) => keep.has(id) || now - (p.createdAt ?? 0) < PRUNE_GRACE_MS))
}

export function alarmMessage(deviceName: string) { const name = deviceName.trim(); return `${/^جهاز(\s|$)/.test(name) ? name : `جهاز ${name}`}: خلص الوقت الذي حددته` }

export function formatRemaining(ms: number): string {
  const total = Math.ceil(ms / 1000)
  const h = Math.floor(total / 3600), m = Math.floor((total % 3600) / 60), s = total % 60
  const p = (n: number) => String(n).padStart(2, '0')
  return h > 0 ? `${h}:${p(m)}:${p(s)}` : `${p(m)}:${p(s)}`
}
