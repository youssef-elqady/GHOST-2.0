/**
 * One shape for an elapsed length of time (owner, 4 Dec 2026).
 *
 * The product showed the same kind of figure four ways: "6.56" hours in reports, "10 س 5 د" in shifts, "02:13" on a
 * device timer and a date range in attendance. Every elapsed length now reads with its units:
 *
 *   5 س 12 د      an hour or more (minutes drop when they are zero)
 *   12 د 05 ث     under an hour, seconds kept
 *   45 ث          under a minute
 */
export function formatSpan(rawSeconds: number): string {
  const total = Math.max(0, Math.round(Number.isFinite(rawSeconds) ? rawSeconds : 0))
  const h = Math.floor(total / 3600)
  const m = Math.floor((total % 3600) / 60)
  const s = total % 60
  if (h > 0) return m === 0 ? `${h} س` : `${h} س ${m} د`
  if (m > 0) return `${m} د ${String(s).padStart(2, '0')} ث`
  return `${s} ث`
}

/** The same figure from a decimal hour count, which is how the reports API reports play time. */
export const formatHours = (hours: number) => formatSpan((Number.isFinite(hours) ? hours : 0) * 3600)

/**
 * One shape for a percentage (owner, 4 Dec 2026): the sign follows the value, one decimal everywhere, and the value
 * carries a leading LRM so RTL never pushes the "%" in front of the number ("83.9%", never "%83.9" or "47.32%").
 */
export function percentText(value: number, digits = 1): string {
  const v = Number.isFinite(value) ? value : 0
  return `\u200E${v.toFixed(digits)}%`
}
