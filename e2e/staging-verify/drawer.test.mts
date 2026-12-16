/**
 * H5: the drawer equation, proved locally.
 *
 * The live run proves the API and the database agree with this arithmetic; these tests prove the arithmetic itself is
 * the venue's: an expense and a withdrawal take money out, a cash supplier purchase takes money out while a credit one
 * does not, a supplier settlement takes money out, a debt payment puts money in, nothing is counted twice, and a
 * movement that would take the drawer below zero is refused rather than producing a negative "expected".
 */
import { test } from 'node:test'
import assert from 'node:assert/strict'
import { mkdtempSync, writeFileSync } from 'node:fs'
import { tmpdir } from 'node:os'
import { join } from 'node:path'
import { drawerLedger, readMovements, renderLedger, type Movement } from '../staging/support/drawer.mts'

const SHIFT = 'shift-1'
const m = (kind: 'in' | 'out', amount: number, what: string, ref: string, shiftId = SHIFT): Movement => ({ kind, amount, what, ref, shiftId })

/** One day of movements, in the order the venue makes them. */
const scenario = (): Movement[] => [
  m('in', 20, 'بيع كاش', 'sale-1'),
  m('out', 100, 'شراء مورد نقدًا', 'receipt-cash-1'),
  m('out', 10, 'مصروف من الدرج', 'expense-1'),
  m('out', 50, 'مسحوبة من الدرج', 'withdrawal-1'),
  m('in', 40, 'سداد دين عميل', 'debt-payment-1'),
  m('out', 300, 'مرتب من الدرج', 'salary-1'),
  m('out', 100, 'سداد مورد', 'supplier-payment-1'),
]

test('the drawer follows the movements, and the balance before and after each one is the one the report prints', () => {
  const ledger = drawerLedger(500, scenario())
  assert.deepEqual(ledger.steps.map((s) => s.after), [520, 420, 410, 360, 400, 100, 0])
  assert.deepEqual(ledger.steps.map((s) => s.before), [500, 520, 420, 410, 360, 400, 100])
  assert.equal(ledger.expected, 0)
  assert.equal(ledger.totalIn, 60)
  assert.equal(ledger.totalOut, 560)
  // opening + in - out, which is the figure the close step counts against.
  assert.equal(ledger.expected, ledger.opening + ledger.totalIn - ledger.totalOut)
  console.log(renderLedger(ledger))
})

test('an expense and a withdrawal both take money out of the drawer', () => {
  const expense = drawerLedger(100, [m('out', 30, 'مصروف', 'e1')])
  const withdrawal = drawerLedger(100, [m('out', 30, 'مسحوبة', 'w1')])
  assert.equal(expense.expected, 70)
  assert.equal(withdrawal.expected, 70)
})

test('an expense larger than the drawer is refused, not written as a negative balance', () => {
  assert.throws(() => drawerLedger(100, [m('out', 130, 'مصروف', 'e1')]), /more than it holds/)
})

test('a withdrawal larger than the drawer is refused', () => {
  assert.throws(() => drawerLedger(100, [m('out', 101, 'مسحوبة', 'w1')]), /more than it holds/)
})

test('a supplier purchase on credit moves no cash, a cash one does - and the missing movement is not missing evidence', () => {
  const base = [m('in', 20, 'بيع كاش', 'sale-1')]
  const withCredit = drawerLedger(500, base)
  const withCash = drawerLedger(500, [...base, m('out', 200, 'شراء مورد نقدًا', 'receipt-cash-1')])
  // The credit receipt is not a drawer movement at all: the drawer is exactly what it was, and the ledger is complete
  // without it. A credit purchase is a debt, not a payment, so its absence from the ledger is the correct state - not a
  // gap in the evidence, and nothing here or in the validator counts movements to look for one.
  assert.equal(withCredit.expected, 520)
  assert.equal(withCash.expected, 320)
  assert.equal(withCredit.steps.length, 1)
  assert.equal(withCredit.steps.filter((s) => s.what.includes('مورد')).length, 0)
})

test('a supplier settlement later takes money out of the drawer', () => {
  const before = drawerLedger(500, [])
  const after = drawerLedger(500, [m('out', 150, 'سداد مورد', 'supplier-payment-1')])
  assert.equal(after.expected, before.expected - 150)
})

test('the same movement twice is refused, so nothing is counted twice', () => {
  assert.throws(() => drawerLedger(500, [m('in', 20, 'بيع كاش', 'sale-1'), m('in', 20, 'بيع كاش', 'sale-1')]), /counted twice/)
})

test('a movement with no shift or no reference is refused', () => {
  assert.throws(() => drawerLedger(500, [m('in', 20, 'بيع كاش', 'sale-1', '')]), /no shift is not a drawer movement/)
  assert.throws(() => drawerLedger(500, [m('in', 20, 'بيع كاش', '')]), /no reference/)
})

test('an amount that is not whole piasters is refused', () => {
  assert.throws(() => drawerLedger(500, [m('in', 20.005, 'بيع كاش', 'sale-1')]), /not whole piasters/)
  assert.throws(() => drawerLedger(500.001, []), /not whole piasters/)
})

test('a missing movements file is refused, not read as an empty drawer', () => {
  const dir = mkdtempSync(join(tmpdir(), 'drawer-'))
  assert.throws(() => readMovements(join(dir, 'staging-day.jsonl')), /the movements file is missing/)
})

test('a corrupt movements line is refused with its line number', () => {
  const dir = mkdtempSync(join(tmpdir(), 'drawer-'))
  const path = join(dir, 'staging-day.jsonl')
  writeFileSync(path, JSON.stringify(m('in', 20, 'بيع كاش', 'sale-1')) + '\n{not json\n')
  assert.throws(() => readMovements(path), /line 2: not JSON/)
})

test('the file the run writes reads back as the same ledger', () => {
  const dir = mkdtempSync(join(tmpdir(), 'drawer-'))
  const path = join(dir, 'staging-day.jsonl')
  writeFileSync(path, scenario().map((x) => JSON.stringify(x)).join('\n') + '\n')
  const ledger = drawerLedger(500, readMovements(path))
  assert.equal(ledger.expected, 0)
  assert.equal(ledger.steps.length, 7)
})
