import assert from 'node:assert/strict'
import test from 'node:test'
import { adminDayCardVisible } from '../lib/attendance-card.ts'

// Owner, 12 Dec 2026: the card on the workers page lists the people paid by the day only, so a venue with no day-rate
// person shows no card at all, and a cashier never appears on it.
const day = (rows: unknown[], available = false) => ({ available, rows })

test('a day with somebody on a day rate shows the card', () => {
  assert.equal(adminDayCardVisible(day([{ workerId: 'w1' }])), true)
})

test('the card is not tied to the evening hour: the admin picks the day he wants', () => {
  assert.equal(adminDayCardVisible(day([{ workerId: 'w1' }], false)), true)
})

test('nobody on a day rate means no card, which is every venue staffed by cashiers alone', () => {
  assert.equal(adminDayCardVisible(day([])), false)
})

test('no data at all is no card', () => {
  assert.equal(adminDayCardVisible(null), false)
  assert.equal(adminDayCardVisible(undefined), false)
})
