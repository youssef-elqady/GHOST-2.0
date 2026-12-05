import { test } from 'node:test'
import assert from 'node:assert/strict'
import { fullSalaryHandover } from '../lib/worker-pay.ts'

// The owner's case: salary 9,000, advances 1,200, earned 282, nothing else paid.
test('a full salary with 1,200 already advanced hands over 7,800 and leaves nothing against him', () => {
  const result = fullSalaryHandover({ monthlyAmount: 9000, paid: 0, advances: 1200 })
  assert.equal(result.handover, 7800) // what leaves the treasury
  assert.equal(result.after, 0)       // what the salary ledger records against him
})

test('nothing paid and nothing advanced hands over the whole salary and closes the month', () => {
  assert.deepEqual(fullSalaryHandover({ monthlyAmount: 9000, paid: 0, advances: 0 }), { handover: 9000, after: 0 })
})

test('a part already paid is not paid twice', () => {
  assert.deepEqual(fullSalaryHandover({ monthlyAmount: 9000, paid: 3000, advances: 0 }), { handover: 6000, after: 0 })
})

test('advances above what is left hand over nothing and leave the excess against him', () => {
  const result = fullSalaryHandover({ monthlyAmount: 9000, paid: 500, advances: 9000 })
  assert.equal(result.handover, 0)
  assert.equal(result.after, -500)
})

test('the two figures always add up to the month: paid + handover + advances − after = salary', () => {
  for (const input of [
    { monthlyAmount: 9000, paid: 0, advances: 1200 },
    { monthlyAmount: 7000, paid: 2500, advances: 300 },
    { monthlyAmount: 4500, paid: 4500, advances: 0 },
  ]) {
    const { handover, after } = fullSalaryHandover(input)
    const total = Math.round((input.paid + handover + input.advances - after) * 100) / 100
    assert.equal(total, input.monthlyAmount)
  }
})
