import test from 'node:test'
import assert from 'node:assert/strict'

type Call = { url: string; auth: string | null; credentials?: string }
const calls: Call[] = []
let mode: 'refresh-ok' | 'refresh-fail' = 'refresh-ok'
const auth = (t: string) => ({ status: 'authenticated', tokenType: 'Bearer', accessToken: t, expiresAtUtc: '2099-01-01T00:00:00Z', user: { id: '1', username: 'a', fullName: 'A', roles: ['Admin'] } })

;(globalThis as unknown as { window: unknown }).window = { dispatchEvent() {} }
globalThis.fetch = (async (url: string, init: RequestInit = {}) => {
  const headers = new Headers(init.headers)
  calls.push({ url: String(url), auth: headers.get('Authorization'), credentials: init.credentials })
  if (String(url).endsWith('/health/ready')) return Response.json({ status: 'Ready' })
  if (String(url).endsWith('/api/auth/refresh')) {
    await new Promise((r) => setTimeout(r, 20))
    return mode === 'refresh-ok' ? Response.json(auth('NEW')) : Response.json({ error: 'invalid_session' }, { status: 401 })
  }
  return headers.get('Authorization') === 'Bearer NEW' ? Response.json([{ id: 'd' }]) : new Response(null, { status: 401 })
}) as typeof fetch

const api = await import('../lib/ghost-api.ts')

test('401 refreshes once, retries with the new token, and notifies the provider', async () => {
  calls.length = 0
  let notified = ''
  api.configureApiAuth({ token: 'OLD', onRefreshed: (a) => { notified = a.accessToken } })
  const devices = await api.getDevices('OLD')
  assert.equal(devices.length, 1)
  assert.equal(notified, 'NEW')
  assert.deepEqual(calls.map((c) => c.auth), ['Bearer OLD', null, null, 'Bearer NEW'])
  assert.ok(calls.filter((c) => !c.url.endsWith('/health/ready')).every((c) => c.credentials === 'include'))
})

test('parallel 401s share one refresh call', async () => {
  calls.length = 0
  api.configureApiAuth({ token: 'OLD' })
  await Promise.all([api.getDevices('OLD'), api.getDevices('OLD'), api.getDevices('OLD')])
  assert.equal(calls.filter((c) => c.url.endsWith('/api/auth/refresh')).length, 1)
})

test('failed refresh does not retry in a loop and surfaces an error', async () => {
  calls.length = 0
  mode = 'refresh-fail'
  api.configureApiAuth({ token: 'OLD' })
  await assert.rejects(() => api.getDevices('OLD'))
  assert.equal(calls.length, 3)
})

test('login 401 never triggers a refresh', async () => {
  calls.length = 0
  await assert.rejects(() => api.login('a', 'b'))
  assert.equal(calls.filter((c) => c.url.endsWith('/api/auth/refresh')).length, 0)
})

test('operations client: current shift 404 becomes null, session list builds its query, checkout sends the key', async () => {
  const seen: { url: string; body?: string }[] = []
  globalThis.fetch = (async (url: string, init: RequestInit = {}) => {
    seen.push({ url: String(url), body: init.body as string | undefined })
    if (String(url).includes('/shifts/current')) return Response.json({ error: 'Not found.' }, { status: 404 })
    return Response.json({ items: [], page: 1, pageSize: 25, totalCount: 0 })
  }) as typeof fetch
  api.configureApiAuth({ token: 'T' })
  assert.equal(await api.getCurrentShift('T'), null)
  await api.listSessions('T', { status: 'Active', page: 2 })
  assert.ok(seen[1].url.endsWith('/api/sessions?status=Active&page=2'))
  const key = api.newIdempotencyKey()
  await api.checkout('T', { shiftId: 's', items: [{ productId: 'p', quantity: 1 }], idempotencyKey: key })
  assert.equal(JSON.parse(seen[2].body!).idempotencyKey, key)
})


test('readiness failure backs off safely without rotating or ending the session', async () => {
  let probes = 0
  let rotations = 0
  api.clearRefreshUncertainty()
  globalThis.fetch = (async (url: string) => {
    if (String(url).endsWith('/health/ready')) { probes++; return new Response(null, { status: 503 }) }
    rotations++; return Response.json(auth('NEW'))
  }) as typeof fetch
  await assert.rejects(() => api.refreshAccessToken(), (e: unknown) => e instanceof api.RefreshUnavailableError && !e.ambiguous)
  assert.equal(probes, 3)
  assert.equal(rotations, 0)
})

test('readiness retry can recover before the single rotating POST', async () => {
  let probes = 0
  let rotations = 0
  globalThis.fetch = (async (url: string) => {
    if (String(url).endsWith('/health/ready')) return new Response(null, { status: ++probes < 2 ? 503 : 200 })
    rotations++; return Response.json(auth('NEW'))
  }) as typeof fetch
  assert.equal((await api.refreshAccessToken())?.accessToken, 'NEW')
  assert.equal(probes, 2)
  assert.equal(rotations, 1)
})

test('lost rotation response is never replayed automatically, even on another caller', async () => {
  let rotations = 0
  globalThis.fetch = (async (url: string) => {
    if (String(url).endsWith('/health/ready')) return new Response(null, { status: 200 })
    rotations++; throw new TypeError('response lost after commit')
  }) as typeof fetch
  await assert.rejects(() => api.refreshAccessToken(), (e: unknown) => e instanceof api.RefreshUnavailableError && e.ambiguous)
  await assert.rejects(() => api.refreshAccessToken(), api.RefreshUnavailableError)
  assert.equal(rotations, 1)
  api.clearRefreshUncertainty()
})

test('500 after rotation is ambiguous, explicit invalid_session is the only terminal reply', async () => {
  let fail = true
  globalThis.fetch = (async (url: string) => String(url).endsWith('/health/ready') ? new Response(null, { status: 200 }) : fail ? Response.json({ error: 'server_error' }, { status: 500 }) : Response.json({ error: 'invalid_session' }, { status: 401 })) as typeof fetch
  await assert.rejects(() => api.refreshAccessToken(), (e: unknown) => e instanceof api.RefreshUnavailableError && e.ambiguous)
  api.clearRefreshUncertainty(); fail = false
  assert.equal(await api.refreshAccessToken(), null)
})

// A 503 refresh_busy is the server saying "a concurrent refresh won, nothing was revoked, try again": it is not a
// sign-out and it must not latch. It is retried at once, because the grace window closes ten seconds after the winning
// consumption and a slow retry would present a spent token.
test('refresh_busy is retried at once and never latches the session', async () => {
  api.clearRefreshUncertainty()
  let rotations = 0
  globalThis.fetch = (async (url: string) => {
    if (String(url).endsWith('/health/ready')) return new Response(null, { status: 200 })
    rotations++
    if (rotations === 1) return Response.json({ error: 'refresh_busy', retry: true }, { status: 503 })
    return Response.json(auth('NEW'))
  }) as typeof fetch

  const session = await api.refreshAccessToken()
  assert.equal(session?.accessToken, 'NEW')
  assert.equal(rotations, 2)

  // Nothing was latched: the next refresh still goes to the server instead of throwing at the door.
  const again = await api.refreshAccessToken()
  assert.equal(again?.accessToken, 'NEW')
  assert.equal(rotations, 3)
})

test('a second refresh_busy latches as uncertain instead of signing the cashier out', async () => {
  api.clearRefreshUncertainty()
  let rotations = 0
  globalThis.fetch = (async (url: string) => {
    if (String(url).endsWith('/health/ready')) return new Response(null, { status: 200 })
    rotations++
    return Response.json({ error: 'refresh_busy', retry: true }, { status: 503 })
  }) as typeof fetch

  await assert.rejects(() => api.refreshAccessToken(), (e: unknown) => e instanceof api.RefreshUnavailableError && e.ambiguous)
  assert.equal(rotations, 2, 'one immediate retry, never a chain')
  api.clearRefreshUncertainty()
})

// The reachable trigger for the single retry is the 8 second AbortSignal.timeout on the refresh POST, not a page
// navigation: a navigation tears the page's JavaScript down instead of raising an error here. These three tests pin
// exactly that path, and the two ways it must not become a sign-out.
const timedOut = () => new DOMException('The operation was aborted due to timeout', 'TimeoutError')

test('a refresh cut off by its own 8 second timeout is retried once and can recover', async () => {
  api.clearRefreshUncertainty()
  let rotations = 0
  globalThis.fetch = (async (url: string) => {
    if (String(url).endsWith('/health/ready')) return new Response(null, { status: 200 })
    rotations++
    if (rotations === 1) throw timedOut()
    return Response.json(auth('NEW'))
  }) as typeof fetch

  const session = await api.refreshAccessToken()

  assert.equal(session?.accessToken, 'NEW')
  assert.equal(rotations, 2)
})

test('a timeout followed by an explicit invalid_session stays ambiguous instead of signing the cashier out', async () => {
  api.clearRefreshUncertainty()
  let rotations = 0
  globalThis.fetch = (async (url: string) => {
    if (String(url).endsWith('/health/ready')) return new Response(null, { status: 200 })
    rotations++
    if (rotations === 1) throw timedOut()
    return Response.json({ error: 'invalid_session' }, { status: 401 })
  }) as typeof fetch

  // The first attempt may have rotated the token and lost the answer, so the retry's 401 could be our own doing.
  await assert.rejects(() => api.refreshAccessToken(), (e: unknown) => e instanceof api.RefreshUnavailableError && e.ambiguous)
  assert.equal(rotations, 2)
  api.clearRefreshUncertainty()
})

test('a refresh that fails for any other reason is never replayed', async () => {
  api.clearRefreshUncertainty()
  let rotations = 0
  globalThis.fetch = (async (url: string) => {
    if (String(url).endsWith('/health/ready')) return new Response(null, { status: 200 })
    rotations++
    throw new TypeError('Failed to fetch')
  }) as typeof fetch

  await assert.rejects(() => api.refreshAccessToken(), (e: unknown) => e instanceof api.RefreshUnavailableError && e.ambiguous)
  assert.equal(rotations, 1)
  api.clearRefreshUncertainty()
})
