import test from 'node:test'
import assert from 'node:assert/strict'
import { reconciliation } from '../lib/reconciliation.ts'

test('only a shortage is not matching', () => {
  assert.equal(reconciliation(null), null)
  assert.deepEqual(reconciliation(-0.01), { ok: false, label: 'غير مطابق (عجز)' })
  assert.deepEqual(reconciliation(0), { ok: true, label: 'مطابق' })
  assert.deepEqual(reconciliation(25), { ok: true, label: 'مطابق (زيادة)' })
})
