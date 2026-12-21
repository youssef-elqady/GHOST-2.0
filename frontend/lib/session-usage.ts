/**
 * The play time and the running cost the staff screen shows for one session.
 *
 * This is the screen's own copy of the server's rule, kept apart from the component so it can be tested and compared
 * against the server on the same cases (shared/session-usage-cases.json). Time is the time inside the segments minus
 * the pauses, counted once however many pause rows cover the same minutes and clipped to the segment, exactly as
 * SessionSegment.GetBillableDuration does it on the server. The server computes the final bill.
 */
export type UsagePause = { startedAt: string; endedAt?: string | null }
export type UsageSegment = { startedAt: string; endedAt?: string | null; appliedHourlyRate: number; pauses: UsagePause[] }
export type UsageDetail = { segments: UsageSegment[] }

type Interval = { from: number; to: number }

/** The paused stretches of one segment, merged and clipped to the segment, so overlapping rows are deducted once. */
function pausedIntervals(segment: UsageSegment, end: number): Interval[] {
  const started = Date.parse(segment.startedAt)
  const rows: Interval[] = []
  for (const pause of segment.pauses) {
    const from = Math.max(Date.parse(pause.startedAt), started)
    const to = Math.min(pause.endedAt ? Date.parse(pause.endedAt) : end, end)
    if (Number.isFinite(from) && Number.isFinite(to) && to > from) rows.push({ from, to })
  }
  rows.sort((a, b) => a.from - b.from)
  const merged: Interval[] = []
  for (const row of rows) {
    const last = merged[merged.length - 1]
    if (last && row.from <= last.to) last.to = Math.max(last.to, row.to)
    else merged.push({ ...row })
  }
  return merged
}

/** Seconds actually played and the running cost estimate (rate x played time; the server computes the final bill). */
export function computeUsage(detail: UsageDetail, nowMs: number) {
  let seconds = 0
  let cost = 0
  for (const seg of detail.segments) {
    const started = Date.parse(seg.startedAt)
    const end = seg.endedAt ? Date.parse(seg.endedAt) : nowMs
    if (!Number.isFinite(started) || !Number.isFinite(end) || end <= started) continue
    let played = end - started
    for (const pause of pausedIntervals(seg, end)) played -= pause.to - pause.from
    played = Math.max(0, played) / 1000
    seconds += played
    cost += (played / 3600) * seg.appliedHourlyRate
  }
  return { seconds, cost }
}

/**
 * Play time left before a timed session's limit runs out, from the play time already used. Null for a session with no
 * limit. A pause extends the limit, so this holds still while the session is paused and counts down while it plays.
 */
export function remainingLimitSeconds(timeLimitMinutes: number | null | undefined, playedSeconds: number): number | null {
  if (timeLimitMinutes === null || timeLimitMinutes === undefined || !Number.isFinite(timeLimitMinutes) || timeLimitMinutes <= 0) return null
  return Math.max(0, Math.ceil(timeLimitMinutes * 60 - playedSeconds))
}

/** A session as the list endpoint sends it, with the moment the list was read. */
export type TimedSessionSummary = {
  startedAt: string
  status?: string
  timeLimitMinutes?: number | null
  billableSeconds?: number | null
  /** When this row was read from the server; the seconds since are added while the device is playing. */
  billableAsOf?: number
  /** true when the device is paused, false when it is playing, null when the device state is not known. */
  paused?: boolean | null
}

/**
 * Play time for a session taken from the list. The list refreshes every 45 seconds, so the seconds since it was read are
 * added while the device is known to be playing. A paused session, or one whose device state is unknown, is not
 * extrapolated: a siren that rings early is worse than one that rings a few seconds late.
 */
export function playedSecondsNow(session: TimedSessionSummary, now: number): number | null {
  const played = session.billableSeconds
  if (played === null || played === undefined || !Number.isFinite(played)) return null
  if (session.paused !== false || session.billableAsOf === undefined) return played
  return played + Math.max(0, (now - session.billableAsOf) / 1000)
}
