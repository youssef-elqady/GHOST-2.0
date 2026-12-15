import assert from 'node:assert/strict'
import test from 'node:test'
import { activityLines, isDrink, marginOf, settleStatement, totalsOf } from '../lib/profit-blocks.ts'

const category = (name: string, revenue: number, cost: number, units = 1) => ({ category: name, units, revenue, cost })

test('drinks are the POS drink sections, everything else is a product', () => {
  assert.equal(isDrink(category('مشروبات غازية', 0, 0)), true)
  assert.equal(isDrink(category('شاي وقهوة', 0, 0)), true)
  assert.equal(isDrink(category('عصائر فريش', 0, 0)), true)
  assert.equal(isDrink(category('ميلك شيك', 0, 0)), true)
  assert.equal(isDrink(category('سناكس أخرى', 0, 0)), false)
  assert.equal(isDrink(category('حلويات وشوكولاتة', 0, 0)), false)
  assert.equal(isDrink(category('إضافات', 0, 0)), false)
})

test('the three activity lines are play time, drinks and products, and each is one row', () => {
  const lines = activityLines({
    gamingRevenue: 300,
    categories: [category('مشروبات غازية', 200, 80), category('سناكس أخرى', 50, 20)],
  })
  assert.deepEqual(lines.map((l) => l.key), ['gaming', 'drinks', 'products'])
  assert.deepEqual(lines[0].totals, { units: 0, revenue: 300, cost: 0, profit: 300 })
  assert.deepEqual(lines[1].totals, { units: 1, revenue: 200, cost: 80, profit: 120 })
  assert.deepEqual(lines[2].totals, { units: 1, revenue: 50, cost: 20, profit: 30 })
})

test('a line with nothing in it on the period is left out', () => {
  const lines = activityLines({ gamingRevenue: 0, categories: [category('مشروبات غازية', 200, 80)] })
  assert.deepEqual(lines.map((l) => l.key), ['drinks'])
})

test('the lines add up to the statement they sit above, to the piaster', () => {
  const lines = activityLines({
    gamingRevenue: 1000.1,
    categories: [category('مشروبات غازية', 300.2, 120.05), category('سناكس أخرى', 200.2, 80.05), category('عصائر فريش', 99.5, 40.25)],
  })
  const statement = settleStatement(lines, { discount: 0, refunds: 50.1, returnedToStockCost: 20.05, expenses: 120, serverGrossProfit: 0, serverNetProfit: 0 })
  // Same arithmetic the server does: revenue − cost − refunds + goods back on the shelf, then minus the expenses.
  assert.equal(statement.revenue, 1600)
  assert.equal(statement.cost, 240.35)
  assert.equal(statement.activityProfit, 1359.65)
  assert.equal(statement.grossProfit, 1329.6)
  assert.equal(statement.netProfit, 1209.6)
})

test('a discount comes off under the activity lines, so the page reaches the invoice total', () => {
  // The owner's case: an invoice of 100 with a 50 discount. The lines carry the pre-discount 100 - what was priced and
  // what the item rows say - the discount is its own row, and what the venue actually recorded is 50. The server's
  // statement does the same thing, so the page reconciles instead of reading 50 too high (15 Dec 2026).
  const lines = activityLines({ gamingRevenue: 100, categories: [] })
  const statement = settleStatement(lines, { discount: 50, refunds: 0, returnedToStockCost: 0, expenses: 0, serverGrossProfit: 50, serverNetProfit: 50 })
  assert.equal(statement.revenue, 100)
  assert.equal(statement.discount, 50)
  assert.equal(statement.activityProfit, 100)
  assert.equal(statement.grossProfit, 50)
  assert.equal(statement.netProfit, 50)
  assert.equal(statement.reconciles, true)
  // And the rows still add up to the total the page prints.
  assert.equal(statement.revenue - statement.discount - statement.refunds, statement.grossProfit)
})

test('the page knows when its own lines do not reach the server figure', () => {
  const lines = activityLines({ gamingRevenue: 100, categories: [] })
  const honest = settleStatement(lines, { discount: 0, refunds: 0, returnedToStockCost: 0, expenses: 0, serverGrossProfit: 100, serverNetProfit: 100 })
  assert.equal(honest.reconciles, true)
  const short = settleStatement(lines, { discount: 0, refunds: 0, returnedToStockCost: 0, expenses: 0, serverGrossProfit: 140, serverNetProfit: 140 })
  assert.equal(short.reconciles, false)
})

test('a margin is shown only when there is a profit, and a loss is not dressed as a percentage', () => {
  assert.equal(marginOf(100, 40), 40)
  assert.equal(marginOf(300, 100), 33.3)
  assert.equal(marginOf(100, 0), null)
  assert.equal(marginOf(100, -40), null)
  assert.equal(marginOf(0, 10), null)
})

test('totals are summed in piasters so a total row matches its own rows', () => {
  const totals = totalsOf([category('أ', 10.1, 3.3), category('ب', 20.2, 6.6), category('ج', 30.3, 9.9)])
  assert.equal(totals.revenue, 60.6)
  assert.equal(totals.cost, 19.8)
  assert.equal(totals.profit, 40.8)
})
