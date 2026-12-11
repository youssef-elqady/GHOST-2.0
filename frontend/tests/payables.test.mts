import test from 'node:test'
import assert from 'node:assert/strict'
import { canRepay, owedOn, payableTotals, repayableNow } from '../lib/payables.ts'

// Design 3 (approved 11 Dec 2026): what the venue owes him for money his own pocket paid. The repay box offers only
// what will go through: never more than what is left on the payable, never more than the treasury actually holds.

test('owed on a payable is the amount minus what came back', () => {
  assert.equal(owedOn({ amount: 500, settled: 0 }), 500)
  assert.equal(owedOn({ amount: 500, settled: 200 }), 300)
  assert.equal(owedOn({ amount: 500, settled: 500 }), 0)
  assert.equal(owedOn({ amount: 500, settled: 500.4 }), 0)
})

test('the repayable figure is capped by the treasury, not only by what is owed', () => {
  assert.equal(repayableNow(400, 1000), 400)
  assert.equal(repayableNow(400, 150), 150)
  assert.equal(repayableNow(400, 0), 0)
  assert.equal(repayableNow(0, 900), 0)
  assert.equal(repayableNow(-5, 900), 0)
})

test('a repayment passes only inside what is owed and what the treasury holds', () => {
  assert.equal(canRepay(150, 400, 1000), true)
  assert.equal(canRepay(400, 400, 400), true)
  assert.equal(canRepay(0, 400, 1000), false)
  assert.equal(canRepay(-1, 400, 1000), false)
  assert.equal(canRepay(401, 400, 1000), false)
  assert.equal(canRepay(150, 400, 100), false)
  assert.equal(canRepay(10.005, 400, 1000), false)
})

test('the totals leave a cancelled payable out and keep the rest', () => {
  const totals = payableTotals([
    { amount: 500, settled: 200, isCancelled: false },
    { amount: 300, settled: 0, isCancelled: true },
    { amount: 120.5, settled: 120.5, isCancelled: false },
  ])
  assert.equal(totals.paid, 620.5)
  assert.equal(totals.settled, 320.5)
  assert.equal(totals.remaining, 300)
})
