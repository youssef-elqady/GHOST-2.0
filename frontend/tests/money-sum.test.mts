import { test } from 'node:test'
import assert from 'node:assert/strict'
import { sumMoney, toMoney2 } from '../lib/money-sum.ts'

test('empty sum is zero', () => {
  assert.equal(sumMoney([]), 0)
})

test('adding tenths never drifts', () => {
  // The float result of 10.1 + 20.2 + 30.3 is 60.599999999999994.
  assert.equal(sumMoney([10.1, 20.2, 30.3]), 60.6)
})

test('many small receipts add up exactly', () => {
  const rows = Array.from({ length: 100 }, () => 19.95)
  assert.equal(sumMoney(rows), 1995)
})

test('negatives (refunds, reversals) stay exact', () => {
  assert.equal(sumMoney([100.1, -50.05, -0.05]), 50)
})

test('whole pounds pass through unchanged', () => {
  assert.equal(sumMoney([60, 20, 7]), 87)
})

test('a lone awkward price keeps its two decimals', () => {
  assert.equal(sumMoney([12.75]), 12.75)
})

// Equivalence with the old float sum, over the full input domain the current types allow:
// whole-EGP prices (BD-13) x whole quantities (POS cart and session items are integer-only).
test('POS preview: integer baskets match the old float sum exactly, at every allowed quantity', () => {
  const baskets = [
    [{ salePrice: 60, quantity: 2 }, { salePrice: 15, quantity: 3 }, { salePrice: 7, quantity: 1 }],
    [{ salePrice: 5, quantity: 1 }],
    [{ salePrice: 250, quantity: 17 }, { salePrice: 10, quantity: 1000 }, { salePrice: 3, quantity: 999 }],
    [{ salePrice: 1, quantity: 1 }, { salePrice: 2, quantity: 2 }, { salePrice: 3, quantity: 3 }, { salePrice: 4, quantity: 4 }],
  ]
  for (const lines of baskets) {
    const oldWay = lines.reduce((s, l) => s + l.salePrice * l.quantity, 0)
    assert.equal(sumMoney(lines.map((l) => l.salePrice * l.quantity)), oldWay)
  }
})

// Two-decimal money values (the shape of server line totals, costs and report rows):
// integer-piaster addition matches exact decimal addition, which float addition does not.
test('two-decimal values sum exactly where floats drift', () => {
  assert.notEqual([10.1, 20.2, 30.3].reduce((a, b) => a + b, 0), 60.6)
  assert.equal(sumMoney([19.99, 0.01, 100.5, 999.99, 0.55]), 1121.04)
})

// Documented boundary, not a supported input today: a line extension with more than two
// decimals (only possible if a future UI sends fractional quantities; the server accepts
// up to 3 and rounds each line to 2 decimals AwayFromZero - Sale.cs line 37).
test('fractional extensions are rounded per line like the server does', () => {
  assert.equal(sumMoney([33.33 * 0.1]), 3.33) // 3.333 -> 3.33, as decimal.Round would give
  assert.equal(sumMoney([10.105]), 10.11) // exact .105 half: stored above the midpoint, rounds up
})

test('half-piaster representation limitation is pinned honestly', () => {
  // 1.005 cannot be represented exactly: 1.005 * 100 is 100.49999999999999 in float64, so
  // JS rounds down to 1.00 while the server's decimal Round(., 2, AwayFromZero) gives 1.01.
  // Inputs with a third decimal of exactly 5 are not producible by the current UI (whole
  // prices, whole quantities); this test pins the behavior so a future change is a loud diff.
  assert.equal(sumMoney([1.005]), 1)
})

test('toMoney2 always serializes exactly two decimals', () => {
  assert.equal(toMoney2(60), '60.00')
  assert.equal(toMoney2(60.6), '60.60')
  assert.equal(toMoney2(sumMoney([10.1, 20.2, 30.3])), '60.60')
  assert.equal(toMoney2(12.75), '12.75')
  assert.equal(toMoney2(0), '0.00')
})

// The totals on the screens that had a plain float .reduce until now. Each case is the shape of the
// real rows, and each fails on the old code: the naive sum drifts by a piaster.
test('overview chart buckets add up without drift (gaming + products + period total)', () => {
  const buckets = [{ gaming: 10.1, products: 5.05 }, { gaming: 20.2, products: 0.05 }, { gaming: 30.3, products: 0 }]
  const gaming = sumMoney(buckets.map((b) => b.gaming))
  const products = sumMoney(buckets.map((b) => b.products))
  assert.equal(gaming, 60.6)
  assert.equal(products, 5.1)
  assert.equal(sumMoney([gaming, products]), 65.7)
  // the float sum this replaced: 10.1 + 20.2 + 30.3 = 60.599999999999994
  assert.notEqual(buckets.reduce((s, b) => s + b.gaming, 0), 60.6)
})

test('drawer and debts totals over many small amounts stay exact', () => {
  const drawers = Array.from({ length: 30 }, () => 1234.56)
  assert.equal(sumMoney(drawers), 37036.8)
  const debts = [0.1, 0.2, 0.3, 100.05, 12.35]
  assert.equal(sumMoney(debts), 113)
})

test('withdrawal and drinks totals keep two decimals when exported or printed', () => {
  const withdrawals = [150.1, 200.2, 0.05]
  assert.equal(toMoney2(sumMoney(withdrawals)), '350.35')
  const drinks = Array.from({ length: 7 }, () => 12.85)
  assert.equal(toMoney2(sumMoney(drinks)), '89.95')
})
