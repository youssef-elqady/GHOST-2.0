/**
 * One idempotency key per distinct submission. While a submission with the same content is
 * unfinished (double click, retry after a timeout), it reuses its key so the server records it once.
 * After a success the key is dropped, so the same content entered later is a new entry.
 */
const pending = new Map<string, string>()

export async function withAttemptKey<T>(scope: string, payload: unknown, send: (key: string) => Promise<T>): Promise<T> {
  const id = `${scope}:${JSON.stringify(payload)}`
  let key = pending.get(id)
  if (!key) { key = crypto.randomUUID(); pending.set(id, key) }
  const result = await send(key)
  pending.delete(id)
  return result
}
