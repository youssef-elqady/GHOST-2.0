import test from 'node:test'
import assert from 'node:assert/strict'

const urls: string[] = []
;(globalThis as unknown as { window: unknown }).window = { dispatchEvent() {} }
globalThis.fetch = (async (url: string) => { urls.push(String(url)); return Response.json({ items: [], page: 1, pageSize: 25, totalCount: 0 }) }) as typeof fetch
const api = await import('../lib/ghost-api.ts')

test('listShifts sends only the filters that are set, to the real endpoint', async () => {
  urls.length = 0
  await api.listShifts('T', { status: 'Closed', page: 2, pageSize: 25, staffUserId: '' })
  assert.match(urls[0], /\/api\/shifts\?status=Closed&page=2&pageSize=25$/)
})

test('shift detail and cash use the id-scoped endpoints', async () => {
  urls.length = 0
  await api.getShift('T', 'a/b')
  await api.getShiftCash('T', 'abc')
  assert.match(urls[0], /\/api\/shifts\/a%2Fb$/)
  assert.match(urls[1], /\/api\/shifts\/abc\/cash$/)
})

test('closeShift sends the deficit-on-me flag only when chosen', async () => {
  const bodies: string[] = []
  const prev = globalThis.fetch
  globalThis.fetch = (async (_url: string, init?: RequestInit) => { bodies.push(String(init?.body)); return Response.json({}) }) as typeof fetch
  await api.closeShift('T', 'd', 's', 100, 'سبب', true)
  await api.closeShift('T', 'd', 's', 100)
  globalThis.fetch = prev
  assert.equal(JSON.parse(bodies[0]).deficitAsStaffDebt, true)
  assert.equal(JSON.parse(bodies[1]).deficitAsStaffDebt, false)
})
