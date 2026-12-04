/**
 * Where the day's attendance card is pinned (owner, 4 Dec 2026; placement call by the admin the same day): it is the
 * first thing the staff member sees on his own home screen, because otherwise nobody records attendance, and it is not on
 * the till screen, where the pay button wins the space.
 */
export const TILL_TAB = 'products'

export function showsAttendanceCard(activeTab: string): boolean {
  return activeTab !== TILL_TAB
}
