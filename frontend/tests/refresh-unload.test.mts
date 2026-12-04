import test from 'node:test'
import assert from 'node:assert/strict'

// Reviewer round 5, 4 Dec 2026: the browser suite failed because a navigation that lands while a refresh is in flight made
// the next page show "sign in again". The navigation aborts the request, the retry then sees 401, and the client - correctly
// in a live page - cannot tell that from a lost rotation. In a page that is going away it can: nothing was learned, so no
// retry and no uncertainty latch.

const refreshCalls: string[] = []
let handlers: Record<string, (() => void)[]> = {}
const stored: Record<string, string> = {}

;(globalThis as unknown as { window: unknown }).window = {
  location: { pathname: '/admin/sales' },
  addEventListener: (name: string, fn: () => void) => { (handlers[name] ??= []).push(fn) },
  dispatchEvent() { return true },
}
;(globalThis as unknown as { document: unknown }).document = { visibilityState: 'visible' }
;(globalThis as unknown as { localStorage: unknown }).localStorage = {
  getItem: (k: string) => stored[k] ?? null,
  setItem: (k: string, v: string) => { stored[k] = v },
  removeItem: (k: string) => { delete stored[k] },
}

const abort = () => { throw new DOMException('The user aborted a request.', 'AbortError') }
globalThis.fetch = (async (url: string) => {
  const u = String(url)
  if (u.endsWith('/health/ready')) return Response.json({ status: 'Ready' })
  if (u.endsWith('/api/auth/refresh')) { refreshCalls.push(u); abort() }
  return new Response(null, { status: 401 })
}) as typeof fetch

const api = await import('../lib/ghost-api.ts')

test('in a live page an abort still retries once and then stays ambiguous', async () => {
  api.clearRefreshUncertainty()
  refreshCalls.length = 0
  await assert.rejects(
    () => api.refreshAccessToken(),
    (error: unknown) => error instanceof api.RefreshUnavailableError && error.ambiguous === true,
  )
  assert.equal(refreshCalls.length, 2, 'one retry, never a chain')
})

test('a refresh aborted because the page is leaving is not treated as a lost rotation', async () => {
  api.clearRefreshUncertainty()
  for (const fn of handlers.pagehide ?? []) fn()
  refreshCalls.length = 0
  await assert.rejects(
    () => api.refreshAccessToken(),
    (error: unknown) => error instanceof api.RefreshUnavailableError && error.ambiguous === false,
  )
  assert.equal(refreshCalls.length, 1, 'no retry of a rotating token after a teardown')
  assert.equal(stored['ghost-refresh-uncertain-admin'], undefined, 'no uncertainty latch for the next page')
})
