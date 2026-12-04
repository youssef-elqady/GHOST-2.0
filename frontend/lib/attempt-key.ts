/**
 * One idempotency key per distinct submission. While a submission with the same content is
 * unfinished (double click, retry after a timeout), it reuses its key so the server records it once.
 * After a success the key is dropped, so the same content entered later is a new entry.
 */
const pending = new Map<string, string>()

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
  let key = pending.get(id)
  if (!key) { key = crypto.randomUUID(); pending.set(id, key) }
  try {
    const result = await send(key)
    pending.delete(id)
    return result
  } catch (reason) {
    if (isDefiniteRejection(reason)) pending.delete(id)
    throw reason
  }
}
