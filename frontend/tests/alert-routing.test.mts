import test from 'node:test'
import assert from 'node:assert/strict'
import { alertHref, isPersistentAlert } from '../lib/alert-labels.ts'

test('outage alerts lead to their persistent notice, not a generic list', () => {
  assert.equal(alertHref({ type: 'OutageAutoClosed', entityId: 'session-1' }), '/admin/sessions#outage-session-1')
  assert.equal(alertHref({ type: 'OutageReviewPending', entityId: 'session-2' }), '/admin/sessions#outage-notices')
  assert.equal(isPersistentAlert({ type: 'OutageAutoClosed' }), true)
  assert.equal(isPersistentAlert({ type: 'CashShortage' }), false)
})
