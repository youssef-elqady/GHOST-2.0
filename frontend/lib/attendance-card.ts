/*
 * When the attendance card is on screen (owner, 4 Dec 2026). From 8 in the evening while a shift is open, or with a shift
 * that opens later, and it stays until the person answers. The server's `available` carries that hour on the venue's clock,
 * so the screen reads it and never compares hours itself.
 */
export type AttendanceCardDay = { available: boolean; rows: readonly unknown[] }

export function attendanceCardVisible(data: AttendanceCardDay | null | undefined): boolean {
  return !!data && data.available && data.rows.length > 0
}

/**
 * The admin's own card on the workers page (owner, 12 Dec 2026): it lists the people paid by the day, so it shows for the
 * day he picked whatever the hour, and disappears when nobody is on a day rate. Cashiers never reach it.
 */
export function adminDayCardVisible(data: AttendanceCardDay | null | undefined): boolean {
  return !!data && data.rows.length > 0
}
