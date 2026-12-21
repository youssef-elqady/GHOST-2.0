/**
 * The five-minute warning before a timed session's chosen time runs out (owner, 5 Dec 2026).
 *
 * The session closes by itself at the moment its limit ends, so this warning is the staff's only chance to ask the
 * player whether he stays. The limit counts the player's play time, so a pause extends it: the warning appears five
 * minutes of play before the end, holds still while the session is paused, and moves on when it plays again
 * (owner, 21 Dec 2026).
 */
import { playedSecondsNow, remainingLimitSeconds, type TimedSessionSummary } from './session-usage.ts'

export const WARN_BEFORE_END_SECONDS = 300
export const SESSION_WARNINGS_KEY = 'ghost.session-warnings.v1'

/** sessionId -> the limit the staff already answered for. More time brings a fresh warning. */
export type WarningDismissals = Record<string, string>

export type TimedSessionLike = TimedSessionSummary & { id: string }

export type EndWarning = { sessionId: string; limitKey: string; remainingSeconds: number }

/** What a dismissal is filed under: the chosen limit. A pause does not change it, an extension does. */
export function limitKeyOf(session: Pick<TimedSessionLike, 'timeLimitMinutes'>): string | null {
  const minutes = session.timeLimitMinutes
  if (minutes === null || minutes === undefined || !Number.isFinite(minutes) || minutes <= 0) return null
  return String(minutes)
}

/**
 * Seconds of play left before the limit runs out, or null when the session has no limit. Never below zero.
 * A list row without the server's play time falls back to the wall clock from the session start, which is what the
 * screen did before it had the play figure.
 */
export function secondsLeft(session: TimedSessionLike, now: number): number | null {
  const minutes = session.timeLimitMinutes
  if (minutes === null || minutes === undefined || !Number.isFinite(minutes) || minutes <= 0) return null

  const played = playedSecondsNow(session, now)
  if (played !== null) return remainingLimitSeconds(minutes, played)

  const start = Date.parse(session.startedAt)
  return Number.isFinite(start) ? Math.max(0, Math.ceil(minutes * 60 - (now - start) / 1000)) : null
}

export function loadDismissals(storage: Pick<Storage, 'getItem'>): WarningDismissals {
  try {
    const parsed: unknown = JSON.parse(storage.getItem(SESSION_WARNINGS_KEY) ?? '{}')
    if (!parsed || typeof parsed !== 'object' || Array.isArray(parsed)) return {}
    const out: WarningDismissals = {}
    for (const [id, value] of Object.entries(parsed as Record<string, unknown>)) {
      if (typeof value === 'string' && value.length > 0) out[id] = value
    }
    return out
  } catch { return {} }
}

export function saveDismissals(storage: Pick<Storage, 'setItem'>, dismissals: WarningDismissals) {
  try { storage.setItem(SESSION_WARNINGS_KEY, JSON.stringify(dismissals)) } catch { /* the warning shows again after a reload; nothing else changes */ }
}

/**
 * Sessions whose play time is nearly used up and that staff have not answered yet. A session is only warned once per
 * limit: «هيخلص ويقوم» stores that limit, and an extension changes it, so the warning never repeats immediately.
 */
export function dueWarnings(sessions: TimedSessionLike[], now: number, dismissals: WarningDismissals): EndWarning[] {
  const out: EndWarning[] = []
  for (const session of sessions) {
    if (session.status !== 'Active') continue
    const limitKey = limitKeyOf(session)
    if (limitKey === null) continue
    const remainingSeconds = secondsLeft(session, now)
    if (remainingSeconds === null || remainingSeconds <= 0 || remainingSeconds > WARN_BEFORE_END_SECONDS) continue
    if (dismissals[session.id] === limitKey) continue
    out.push({ sessionId: session.id, limitKey, remainingSeconds })
  }
  return out.sort((a, b) => a.remainingSeconds - b.remainingSeconds)
}

/** «هيخلص ويقوم»: the staff know, the session closes at its limit as planned. Nothing is changed on the server. */
export function dismissWarning(dismissals: WarningDismissals, sessionId: string, limitKey: string): WarningDismissals {
  return { ...dismissals, [sessionId]: limitKey }
}

/** Seconds as the product shows time: "4:12" under an hour, "1:04:12" above. */
export function formatWarningClock(seconds: number): string {
  const total = Math.max(0, Math.ceil(seconds))
  const h = Math.floor(total / 3600), m = Math.floor((total % 3600) / 60), s = total % 60
  const p = (n: number) => String(n).padStart(2, '0')
  return h > 0 ? `${h}:${p(m)}:${p(s)}` : `${m}:${p(s)}`
}
