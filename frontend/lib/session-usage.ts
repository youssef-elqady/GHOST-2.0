/**
 * The play time and the running cost the staff screen shows for one session.
 *
 * This is the screen's own copy of the server's rule, kept apart from the component so it can be tested and compared
 * against the server on the same cases (shared/session-usage-cases.json). Time is the time inside the segments minus
 * the pauses; the server computes the final bill.
 */
export type UsagePause = { startedAt: string; endedAt?: string | null }
export type UsageSegment = { startedAt: string; endedAt?: string | null; appliedHourlyRate: number; pauses: UsagePause[] }
export type UsageDetail = { segments: UsageSegment[] }

/** Seconds actually played and the running cost estimate (rate x played time; the server computes the final bill). */
export function computeUsage(detail: UsageDetail, nowMs: number) {
  let seconds = 0
  let cost = 0
  for (const seg of detail.segments) {
    const end = seg.endedAt ? Date.parse(seg.endedAt) : nowMs
    let played = Math.max(0, end - Date.parse(seg.startedAt))
    for (const p of seg.pauses) {
      const pe = p.endedAt ? Date.parse(p.endedAt) : Math.min(nowMs, end)
      played -= Math.max(0, pe - Date.parse(p.startedAt))
    }
    played = Math.max(0, played) / 1000
    seconds += played
    cost += (played / 3600) * seg.appliedHourlyRate
  }
  return { seconds, cost }
}
