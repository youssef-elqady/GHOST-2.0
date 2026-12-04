/**
 * One idempotency key per distinct submission. While a submission with the same content is
 * unfinished (double click, retry after a timeout), it reuses its key so the server records it once.
 * After a success the key is dropped, so the same content entered later is a new entry.
 */
const pending = new Map<string, { key: string; at: number }>()
/**
 * An unfinished attempt is forgotten after this long (reviewer #2, 4 Dec 2026). Without it, an attempt whose outcome
 * nobody resolved kept its key forever, and a later identical entry - a real, separate expense - was swallowed by the
 * server as a replay of the old one. Long enough to cover a retry, short enough that yesterday's entry is not reused.
 */
export const ATTEMPT_KEY_TTL_MS = 5 * 60_000

/**
 * A definite rejection (4xx) means the server refused this entry and nothing was recorded, so the key is dropped: the same
 * content entered later is a new, legitimate entry and must not be swallowed (reviewer #2, 4 Dec 2026). An ambiguous
 * failure - a timeout, a lost connection, a 5xx - may have been recorded, so the key is kept and a retry cannot double it.
 */
export function isDefiniteRejection(reason: unknown): boolean {
  const status = (reason as { status?: unknown } | null)?.status
  return typeof status === 'number' && status >= 400 && status < 500
}

export async function withAttemptKey<T>(scope: string, payload: unknown, send: (key: string) => Promise<T>): Promise<T> {
  const id = `${scope}:${JSON.stringify(payload)}`
  const now = Date.now()
  const held = pending.get(id)
  let key = held && now - held.at <= ATTEMPT_KEY_TTL_MS ? held.key : crypto.randomUUID()
  if (!held || key !== held.key) pending.set(id, { key, at: now })
  try {
    const result = await send(key)
    pending.delete(id)
    return result
  } catch (reason) {
    if (isDefiniteRejection(reason)) pending.delete(id)
    throw reason
  }
}
