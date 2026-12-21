import test from 'node:test'
import assert from 'node:assert/strict'

// Reviewer round 5, 4 Dec 2026: the browser suite failed because a navigation that lands while a refresh is in flight made
// the next page show "sign in again". The navigation aborts the request, the retry then sees 401, and the client - correctly
// in a live page - cannot tell that from a lost rotation. In a page that is going away it can: nothing was learned, so no
// retry and no uncertainty latch.

const refreshCalls: string[] = []
const handlers: Record<string, (() => void)[]> = {}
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

test('a hidden page that is still alive keeps its renewed session', async () => {
  // A minimized kiosk or a background tab reports itself hidden, and it is not leaving: a good answer must be used.
  api.clearRefreshUncertainty()
  // A live page (the previous test tore one down, so bring the flag back to the alive state first).
  for (const fn of handlers.pageshow ?? []) fn()
  ;(globalThis as unknown as { document: { visibilityState: string } }).document.visibilityState = 'hidden'
  const saved = globalThis.fetch
  globalThis.fetch = (async (url: string) => {
    if (String(url).endsWith('/health/ready')) return Response.json({ status: 'Ready' })
    return Response.json({ status: 'authenticated', tokenType: 'Bearer', accessToken: 'HIDDEN-OK', expiresAtUtc: '2099-01-01T00:00:00Z', user: { id: '1', username: 'a', fullName: 'A', roles: ['Admin'] } })
  }) as typeof fetch
  try {
    const auth = await api.refreshAccessToken()
    assert.equal(auth?.accessToken, 'HIDDEN-OK')
  } finally {
    globalThis.fetch = saved
    ;(globalThis as unknown as { document: { visibilityState: string } }).document.visibilityState = 'visible'
  }
})

test('a page restored from the back/forward cache renews again', async () => {
  api.clearRefreshUncertainty()
  for (const fn of handlers.pagehide ?? []) fn()
  for (const fn of handlers.pageshow ?? []) fn()
  const saved = globalThis.fetch
  globalThis.fetch = (async (url: string) => {
    if (String(url).endsWith('/health/ready')) return Response.json({ status: 'Ready' })
    return Response.json({ status: 'authenticated', tokenType: 'Bearer', accessToken: 'RESTORED', expiresAtUtc: '2099-01-01T00:00:00Z', user: { id: '1', username: 'a', fullName: 'A', roles: ['Admin'] } })
  }) as typeof fetch
  try {
    const auth = await api.refreshAccessToken()
    assert.equal(auth?.accessToken, 'RESTORED')
  } finally { globalThis.fetch = saved }
})
