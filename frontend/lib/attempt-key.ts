/**
 * One idempotency key per distinct submission. While a submission with the same content is
 * unfinished (double click, retry after a timeout), it reuses its key so the server records it once.
 * After a success the key is dropped, so the same content entered later is a new entry.
 *
 * The key is kept in sessionStorage, not only in memory (reviewer #2, 4 Dec 2026, P3): an expense or supplier payment sent
 * from a screen that reloaded used to get a NEW key, so an ambiguous failure followed by a reload recorded it twice. The
 * storage is the same one the checkout key uses, and the clock restarts when the entry is sent.
 */
export type AttemptKeyStorage = { getItem(key: string): string | null; setItem(key: string, value: string): void; removeItem(key: string): void }

export const ATTEMPT_KEY_STORAGE = 'ghost-attempt-keys'
/**
 * An unfinished attempt is forgotten after this long (reviewer #2, 4 Dec 2026). Without it, an attempt whose outcome
 * nobody resolved kept its key forever, and a later identical entry - a real, separate expense - was swallowed by the
 * server as a replay of the old one. Long enough to cover a retry, short enough that yesterday's entry is not reused.
 */
export const ATTEMPT_KEY_TTL_MS = 5 * 60_000

const pending = new Map<string, { key: string; at: number }>()

function defaultStorage(): AttemptKeyStorage | null {
  try { return typeof window !== 'undefined' ? window.sessionStorage : null } catch { return null }
}

function readAll(storage: AttemptKeyStorage | null): Record<string, { key: string; at: number }> {
  if (!storage) return {}
  try {
    const raw = storage.getItem(ATTEMPT_KEY_STORAGE)
    if (!raw) return {}
    const parsed = JSON.parse(raw) as Record<string, { key?: unknown; at?: unknown }>
    const out: Record<string, { key: string; at: number }> = {}
    for (const [id, entry] of Object.entries(parsed ?? {})) {
      if (entry && typeof entry.key === 'string' && typeof entry.at === 'number') out[id] = { key: entry.key, at: entry.at }
    }
    return out
  } catch {
    return {}
  }
}

function writeAll(storage: AttemptKeyStorage | null, all: Record<string, { key: string; at: number }>): void {
  if (!storage) return
  try { storage.setItem(ATTEMPT_KEY_STORAGE, JSON.stringify(all)) } catch { /* storage full or blocked: memory still covers this mount */ }
}

function forget(storage: AttemptKeyStorage | null, id: string): void {
  pending.delete(id)
  const all = readAll(storage)
  if (id in all) { delete all[id]; writeAll(storage, all) }
}

/**
 * A definite rejection (4xx) means the server refused this entry and nothing was recorded, so the key is dropped: the same
 * content entered later is a new, legitimate entry and must not be swallowed (reviewer #2, 4 Dec 2026). An ambiguous
 * failure - a timeout, a lost connection, a 5xx - may have been recorded, so the key is kept and a retry cannot double it.
 */
export function isDefiniteRejection(reason: unknown): boolean {
  const status = (reason as { status?: unknown } | null)?.status
  return typeof status === 'number' && status >= 400 && status < 500
}

export async function withAttemptKey<T>(
  scope: string,
  payload: unknown,
  send: (key: string) => Promise<T>,
  storage: AttemptKeyStorage | null = defaultStorage(),
  now: () => number = Date.now,
): Promise<T> {
  const id = `${scope}:${JSON.stringify(payload)}`
  const all = readAll(storage)
  const held = all[id] ?? pending.get(id)
  const at = now()
  const key = held && at - held.at <= ATTEMPT_KEY_TTL_MS ? held.key : crypto.randomUUID()
  // Stamp the key at the moment of the send, so the five minutes cover the request and the reload after it.
  pending.set(id, { key, at })
  writeAll(storage, { ...all, [id]: { key, at } })
  try {
    const result = await send(key)
    forget(storage, id)
    return result
  } catch (reason) {
    if (isDefiniteRejection(reason)) forget(storage, id)
    throw reason
  }
}
