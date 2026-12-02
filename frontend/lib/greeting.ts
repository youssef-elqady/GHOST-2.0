/** The greeting line. The admin-set welcome name wins ("مرحبا يا زوكش"); without one it falls back to the old wording. */
export function greetingText(user: { fullName?: string | null; welcomeName?: string | null } | null | undefined): string {
  const welcome = (user?.welcomeName ?? '').trim()
  if (welcome) return `مرحبا يا ${welcome}`
  const full = (user?.fullName ?? '').trim()
  return full ? `أهلاً ${full}` : 'أهلاً بك في GHOST'
}
