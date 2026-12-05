/**
 * The five-minute warning before a timed session's chosen time runs out (owner, 5 Dec 2026).
 *
 * The session now closes by itself at the moment its limit ends, so this warning is the staff's only chance to ask the
 * player whether he stays. It is tied to the wall-clock end (session start + chosen minutes), which is the same moment
 * the server closes the session; pauses are not deducted from the limit.
 */
export const WARN_BEFORE_END_SECONDS = 300
export const SESSION_WARNINGS_KEY = 'ghost.session-warnings.v1'

/** sessionId -> the end time (ISO) the staff already answered for. A new end time brings a fresh warning. */
export type WarningDismissals = Record<string, string>

export type TimedSessionLike = {
  id: string
  startedAt: string
  status: string
  timeLimitMinutes?: number | null
}

export type EndWarning = { sessionId: string; endIso: string; remainingSeconds: number }

/** The moment the chosen limit ends, in epoch ms, or null for a session with no limit. */
export function endAt(session: Pick<TimedSessionLike, 'startedAt' | 'timeLimitMinutes'>): number | null {
  const minutes = session.timeLimitMinutes
  if (minutes === null || minutes === undefined || !Number.isFinite(minutes) || minutes <= 0) return null
  const start = Date.parse(session.startedAt)
  return Number.isFinite(start) ? start + minutes * 60_000 : null
}

/** Seconds left before the limit ends, or null when the session has no limit. Never below zero. */
export function secondsLeft(session: Pick<TimedSessionLike, 'startedAt' | 'timeLimitMinutes'>, now: number): number | null {
  const end = endAt(session)
  return end === null ? null : Math.max(0, Math.ceil((end - now) / 1000))
}

export function loadDismissals(storage: Pick<Storage, 'getItem'>): WarningDismissals {
  try {
    const parsed: unknown = JSON.parse(storage.getItem(SESSION_WARNINGS_KEY) ?? '{}')
    if (!parsed || typeof parsed !== 'object' || Array.isArray(parsed)) return {}
    const out: WarningDismissals = {}
    for (const [id, value] of Object.entries(parsed as Record<string, unknown>)) {
      if (typeof value === 'string' && Number.isFinite(Date.parse(value))) out[id] = value
    }
    return out
  } catch { return {} }
}

export function saveDismissals(storage: Pick<Storage, 'setItem'>, dismissals: WarningDismissals) {
  try { storage.setItem(SESSION_WARNINGS_KEY, JSON.stringify(dismissals)) } catch { /* the warning shows again after a reload; nothing else changes */ }
}

/**
 * Sessions whose time is nearly up and that staff have not answered yet. A session is only warned once per end time:
 * «هيخلص ويقوم» stores that end time, and an extension moves the end time, so the warning never repeats immediately.
 */
export function dueWarnings(sessions: TimedSessionLike[], now: number, dismissals: WarningDismissals): EndWarning[] {
  const out: EndWarning[] = []
  for (const session of sessions) {
    if (session.status !== 'Active') continue
    const end = endAt(session)
    if (end === null) continue
    const remainingSeconds = Math.ceil((end - now) / 1000)
    if (remainingSeconds <= 0 || remainingSeconds > WARN_BEFORE_END_SECONDS) continue
    const endIso = new Date(end).toISOString()
    if (dismissals[session.id] === endIso) continue
    out.push({ sessionId: session.id, endIso, remainingSeconds })
  }
  return out.sort((a, b) => a.remainingSeconds - b.remainingSeconds)
}

/** «هيخلص ويقوم»: the staff know, the session closes at its end time as planned. Nothing is changed on the server. */
export function dismissWarning(dismissals: WarningDismissals, sessionId: string, endIso: string): WarningDismissals {
  return { ...dismissals, [sessionId]: endIso }
}

/** Seconds as the product shows time: "4:12" under an hour, "1:04:12" above. */
export function formatWarningClock(seconds: number): string {
  const total = Math.max(0, Math.ceil(seconds))
  const h = Math.floor(total / 3600), m = Math.floor((total % 3600) / 60), s = total % 60
  const p = (n: number) => String(n).padStart(2, '0')
  return h > 0 ? `${h}:${p(m)}:${p(s)}` : `${m}:${p(s)}`
}
