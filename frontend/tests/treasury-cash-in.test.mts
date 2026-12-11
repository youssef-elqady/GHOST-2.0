import assert from 'node:assert/strict'
import test from 'node:test'
import { cashInValid, poolAfter, poolBreakdown, CASH_IN_PURPOSE_DEBT_COLLECTION } from '../lib/treasury-cash-in.ts'

const cashIn = (purpose: number, amount: number, drawn: number) =>
  ({ id: `c${purpose}-${amount}`, purpose, amount, drawn, createdAt: '2026-12-11T03:00:00Z', remaining: amount - drawn, signedRemaining: purpose === 2 ? -amount : amount - drawn })

const pool = (drawer: number, cashIns: ReturnType<typeof cashIn>[], closed: { shiftId: string; actualCash: number; alreadyCollected: number; uncollected: number }[] = []) => ({
  poolTotal: drawer + closed.reduce((s, c) => s + c.uncollected, 0) + cashIns.reduce((s, c) => s + c.signedRemaining, 0),
  openShiftId: drawer > 0 ? 's1' : null,
  openDrawerCash: drawer,
  uncollectedClosedShifts: closed,
  unspentCashIns: cashIns,
})

// Owner, 11 Dec 2026: money can come into the treasury with no shift open. The admin has to see what the treasury
// holds before and after, so the form leads with that pair rather than the amount alone.
test('the treasury after the cash-in is the treasury before plus the money', () => {
  assert.equal(poolAfter(1000, 250), 1250)
  assert.equal(poolAfter(0, 250), 250)
})

test('an amount that is not usable leaves the treasury figure where it was', () => {
  assert.equal(poolAfter(1000, 0), 1000)
  assert.equal(poolAfter(1000, -250), 1000)
  assert.equal(poolAfter(1000, Number.NaN), 1000)
})

// The small lines under the big figure are read as parts of it, so they have to add up to it (main, 11 Dec 2026).
test('the three parts add up to the pool total the server reports', () => {
  const p = pool(1300, [cashIn(CASH_IN_PURPOSE_DEBT_COLLECTION, 500, 0)])
  const parts = poolBreakdown(p)
  assert.equal(parts.drawer + parts.closedShifts + parts.cashIns, p.poolTotal)
})

test('a closed shift nobody collected yet is part of the pool and shows as its own part', () => {
  const p = pool(0, [], [{ shiftId: 's0', actualCash: 800, alreadyCollected: 300, uncollected: 500 }])
  const parts = poolBreakdown(p)
  assert.deepEqual(parts, { drawer: 0, closedShifts: 500, cashIns: 0 })
  assert.equal(parts.drawer + parts.closedShifts + parts.cashIns, p.poolTotal)
})

test('a refund cash-in counts against the pool, not for it', () => {
  const p = pool(1000, [cashIn(CASH_IN_PURPOSE_DEBT_COLLECTION, 300, 0), cashIn(2, 120, 0)])
  const parts = poolBreakdown(p)
  assert.equal(parts.cashIns, 180)
  assert.equal(parts.drawer + parts.closedShifts + parts.cashIns, p.poolTotal)
})

test('a cash-in already drawn out adds nothing', () => {
  const p = pool(0, [cashIn(CASH_IN_PURPOSE_DEBT_COLLECTION, 300, 300)])
  assert.equal(poolBreakdown(p).cashIns, 0)
})

test('no pool yet is three zeros, not an error', () => {
  assert.deepEqual(poolBreakdown(null), { drawer: 0, closedShifts: 0, cashIns: 0 })
  assert.deepEqual(poolBreakdown(undefined), { drawer: 0, closedShifts: 0, cashIns: 0 })
})

test('a cash-in has to be a positive amount', () => {
  assert.equal(cashInValid(1), true)
  assert.equal(cashInValid(0), false)
  assert.equal(cashInValid(-1), false)
  assert.equal(cashInValid(Number.NaN), false)
})
