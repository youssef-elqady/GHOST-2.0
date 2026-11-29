/** Stops a redirect ping-pong between two screens: at most 3 redirects of one kind in 10 seconds. */
export function redirectAllowed(kind: string): boolean {
  if (typeof window === 'undefined') return true
  try {
    const key = `ghost-redirects-${kind}`
    const now = Date.now()
    const recent = (JSON.parse(window.sessionStorage.getItem(key) ?? '[]') as number[]).filter((t) => now - t < 10_000)
    if (recent.length >= 3) return false
    window.sessionStorage.setItem(key, JSON.stringify([...recent, now]))
    return true
  } catch { return true }
}
