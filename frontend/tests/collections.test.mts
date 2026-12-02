import test from 'node:test'
import assert from 'node:assert/strict'
import { summarizeCollections } from '../lib/collections.ts'

const shift = (o: Partial<Parameters<typeof summarizeCollections>[0][0]>) => ({ status: 'Closed', openingCash: 0, salesCash: 0, expenses: 0, withdrawals: 0, stockPurchases: 0, refunds: 0, expectedCash: 0, actualCash: 0, ...o })

test('collected = sales cash + debt payments, outs itemised, net is the difference', () => {
  const r = summarizeCollections([shift({ openingCash: 100, salesCash: 500.1, debtPayments: 50, withdrawals: 2, expenses: 30.2 }), shift({ salesCash: 200.2, refunds: 20 })])
  assert.equal(r.collected, 750.3)
  assert.equal(r.totalOut, 52.2)
  assert.equal(r.net, 698.1)
})

test('opening cash is not income, and only open shifts count for what is in the drawers now', () => {
  const r = summarizeCollections([shift({ openingCash: 1000 }), shift({ status: 'Open', openingCash: 100, expectedCash: 160, salesCash: 60 })])
  assert.equal(r.collected, 60)
  assert.equal(r.openDrawers, 160)
  assert.equal(r.openCount, 1)
})

test('empty period is all zeros', () => {
  const r = summarizeCollections([])
  assert.deepEqual([r.collected, r.totalOut, r.net, r.openDrawers], [0, 0, 0, 0])
})
