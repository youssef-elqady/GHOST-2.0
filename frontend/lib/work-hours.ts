/** Hours worked per shift and per employee. Display only, from the existing open and close times. */
export type ShiftSpan = { staffUserId: string; staffName: string | null; openedAt: string; closedAt: string | null }

/** Milliseconds from open to close. A shift still open counts up to `now`. Never negative. */
export function shiftMs(s: Pick<ShiftSpan, 'openedAt' | 'closedAt'>, now: number): number {
  const start = Date.parse(s.openedAt)
  const end = s.closedAt ? Date.parse(s.closedAt) : now
  if (!Number.isFinite(start) || !Number.isFinite(end)) return 0
  return Math.max(0, end - start)
}

/** "5 س 20 د" (minutes rounded down; under one minute shows "أقل من دقيقة"). */
export function formatDuration(ms: number): string {
  const minutes = Math.floor(ms / 60000)
  if (minutes < 1) return 'أقل من دقيقة'
  const h = Math.floor(minutes / 60)
  const m = minutes % 60
  return h === 0 ? `${m} د` : m === 0 ? `${h} س` : `${h} س ${m} د`
}

export type StaffHours = { staffUserId: string; staffName: string; shifts: number; ms: number; hasOpenShift: boolean }

/** Total per employee, most hours first. `hasOpenShift` is true when part of the total is a shift still running. */
export function hoursByStaff(shifts: ShiftSpan[], now: number): StaffHours[] {
  const map = new Map<string, StaffHours>()
  for (const s of shifts) {
    const row = map.get(s.staffUserId) ?? { staffUserId: s.staffUserId, staffName: s.staffName ?? '—', shifts: 0, ms: 0, hasOpenShift: false }
    row.shifts += 1
    row.ms += shiftMs(s, now)
    if (!s.closedAt) row.hasOpenShift = true
    map.set(s.staffUserId, row)
  }
  return [...map.values()].sort((a, b) => b.ms - a.ms)
}

/** Distinct calendar days (on the shop's clock) on which the employee opened a shift. */
export function workedDays(shifts: Pick<ShiftSpan, 'openedAt'>[], timeZone: string): number {
  const fmt = new Intl.DateTimeFormat('en-CA', { timeZone, year: 'numeric', month: '2-digit', day: '2-digit' })
  const days = new Set<string>()
  for (const s of shifts) {
    const t = Date.parse(s.openedAt)
    if (Number.isFinite(t)) days.add(fmt.format(new Date(t)))
  }
  return days.size
}

/** Hours expressed as 12-hour shifts, one decimal. A planning figure only; it changes nothing. */
export function twelveHourShifts(ms: number): number {
  return Math.round((ms / 3_600_000 / 12) * 10) / 10
}

/**
 * The line the admin reads next to a cashier's money while a shift is still open (owner, 4 Dec 2026): no cap and no
 * auto-close, so hours and pay keep growing until the shift is closed, and the screen has to say so. Display only.
 */
export function openShiftNote(
  hasOpenShift: boolean | undefined,
  startedAt: string | null | undefined,
  formatTime: (iso: string) => string,
): string | null {
  if (!hasOpenShift) return null
  const at = startedAt ? formatTime(startedAt) : ''
  return at
    ? `شيفت جاري من ${at}، والساعات والمستحق بيزيدوا لحد ما الشيفت يتقفل`
    : 'شيفت جاري، والساعات والمستحق بيزيدوا لحد ما الشيفت يتقفل'
}
