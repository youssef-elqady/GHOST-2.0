import assert from 'node:assert/strict'
import test from 'node:test'
import { debtPersonRequest } from '../lib/manual-debt-person.ts'

// Owner, 4 Dec 2026: the person is picked from the people already there, and a name that is not there becomes a new
// person. The picked person's id must travel with the debt, or the same person ends up with two balances.
test('a picked customer sends its id and no worker id', () => {
  const r = debtPersonRequest({ kind: 'customer', id: 'c1', name: 'رضا' }, 'اسم تاني')
  assert.deepEqual(r, { debtorName: 'رضا', customerId: 'c1', workerId: null })
})

test('a picked worker sends its id and no customer id', () => {
  const r = debtPersonRequest({ kind: 'worker', id: 'w1', name: 'محمد' }, '')
  assert.deepEqual(r, { debtorName: 'محمد', customerId: null, workerId: 'w1' })
})

test('a new name is sent as a name with no id, so the server makes the person once', () => {
  const r = debtPersonRequest(null, '  سيد  ')
  assert.deepEqual(r, { debtorName: 'سيد', customerId: null, workerId: null })
})
