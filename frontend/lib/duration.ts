/** How long a play segment really lasted, in seconds.
 *
 * The server's billable figure wins when it exists. When it is missing or zero the segment's own clock is used, so a
 * minute of play can never print as 00:00 while money is charged for it (owner's receipt, 21:58).
 */
export function playedSeconds(segment: { billableSeconds?: number | null; startedAt: string; endedAt?: string | null }): number {
  const billed = segment.billableSeconds ?? 0
  if (billed > 0) return Math.round(billed)
  if (!segment.endedAt) return 0
  return Math.max(0, Math.round((Date.parse(segment.endedAt) - Date.parse(segment.startedAt)) / 1000))
}

/** Minutes:seconds, with the seconds kept. 65 s prints as 01:05, not 00:01 and never 00:00. */
export function mmss(rawSeconds: number): string {
  const total = Math.max(0, Math.round(rawSeconds))
  return `${String(Math.floor(total / 60)).padStart(2, '0')}:${String(total % 60).padStart(2, '0')}`
}

/** Hours:minutes:seconds for the screens that show a whole session. */
export function hhmmss(rawSeconds: number): string {
  const total = Math.max(0, Math.round(rawSeconds))
  return `${String(Math.floor(total / 3600)).padStart(2, '0')}:${String(Math.floor((total % 3600) / 60)).padStart(2, '0')}:${String(total % 60).padStart(2, '0')}`
}
