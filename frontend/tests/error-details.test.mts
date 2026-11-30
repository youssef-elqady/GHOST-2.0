import test from 'node:test'
import assert from 'node:assert/strict'
import { ServerMessageError, rawErrorDetails } from '../lib/error-details.ts'
import { request } from '../lib/ghost-api.ts'

test('unknown server text stays out of the main message and is available as opt-in details', async () => {
  const original = globalThis.fetch
  globalThis.fetch = async () => Response.json({ error: 'Unexpected inventory reference <script>not HTML</script>' }, { status: 409 })
  try {
    await assert.rejects(request('/api/products'), (e: unknown) => {
      assert.ok(e instanceof ServerMessageError)
      assert.equal(e.message, 'تعذر إكمال الطلب.')
      assert.equal(e.status, 409)
      assert.match(rawErrorDetails(e)!, /Unexpected inventory/)
      return true
    })
  } finally { globalThis.fetch = original }
})
test('known server messages keep their existing Arabic translation without raw details', async () => {
  const original = globalThis.fetch
  globalThis.fetch = async () => Response.json({ error: 'invalid_request' }, { status: 400 })
  try { await assert.rejects(request('/api/products'), (e: unknown) => { assert.ok(e instanceof Error); assert.equal(e.message, 'راجع الحقول المدخلة وحاول مرة أخرى.'); assert.equal(rawErrorDetails(e), undefined); return true }) }
  finally { globalThis.fetch = original }
})
