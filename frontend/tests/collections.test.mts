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

test('periods: each month standalone, delta vs the previous month, venue timezone bucketing', async () => {
  const { summarizeByPeriod } = await import('../lib/collections.ts')
  const rows = summarizeByPeriod([
    { ...shift({ salesCash: 100, expenses: 20 }), openedAt: '2026-11-10T10:00:00Z' },
    { ...shift({ salesCash: 50 }), openedAt: '2026-11-20T10:00:00Z' },
    // 2026-11-30 23:30 UTC is already December 1 in Cairo
    { ...shift({ salesCash: 200, withdrawals: 40 }), openedAt: '2026-11-30T23:30:00Z' },
  ], 'month', 'Africa/Cairo')
  assert.equal(rows.length, 2)
  assert.equal(rows[0].label, 'نوفمبر 2026')
  assert.equal(rows[0].collected, 150)
  assert.equal(rows[0].net, 130)
  assert.equal(rows[0].deltaVsPrevious, null)
  assert.equal(rows[1].label, 'ديسمبر 2026')
  assert.equal(rows[1].collected, 200)
  assert.equal(rows[1].withdrawals, 40)
  assert.equal(rows[1].net, 160)
  assert.equal(rows[1].deltaVsPrevious, 30)
})

test('periods: quarter and half-year buckets', async () => {
  const { summarizeByPeriod, periodKeyOf } = await import('../lib/collections.ts')
  assert.equal(periodKeyOf('2026-02-10T10:00:00Z', 'quarter', 'Africa/Cairo'), '2026-Q1')
  assert.equal(periodKeyOf('2026-07-01T00:30:00Z', 'half', 'Africa/Cairo'), '2026-H2')
  const rows = summarizeByPeriod([
    { ...shift({ salesCash: 10 }), openedAt: '2026-01-15T10:00:00Z' },
    { ...shift({ salesCash: 20 }), openedAt: '2026-03-15T10:00:00Z' },
    { ...shift({ salesCash: 40 }), openedAt: '2026-05-15T10:00:00Z' },
  ], 'quarter', 'Africa/Cairo')
  assert.deepEqual(rows.map((r) => r.label), ['الربع 1 · 2026', 'الربع 2 · 2026'])
  assert.equal(rows[0].collected, 30)
  assert.equal(rows[1].deltaVsPrevious, 10)
})

test('what the drawer really holds is the counted cash, and a shortage is a debt on the opener, not cash', () => {
  // 109 sold, the cashier counted 100 and took the 9 on themself: the drawer holds 100, the 9 is a debt.
  const r = summarizeCollections([shift({ openingCash: 0, salesCash: 109, expectedCash: 109, actualCash: 100 })])
  assert.equal(r.collected, 109)
  assert.equal(r.inDrawer, 100)
  assert.equal(r.shortage, 9)
  assert.equal(r.surplus, 0)
})

test('a surplus is money in the drawer, never a negative shortage', () => {
  const r = summarizeCollections([shift({ salesCash: 100, expectedCash: 100, actualCash: 105 }), shift({ salesCash: 50, expectedCash: 50, actualCash: 45 })])
  assert.equal(r.shortage, 5)
  assert.equal(r.surplus, 5)
})

test('carried cash is counted once: one drawer, not one count per shift', () => {
  // Shift A opens with nothing and closes at 500. Shift B opens with exactly that 500 and closes at 800.
  // The drawer holds 800, not 1300: B's count already contains the cash A left in it. This is the figure the
  // treasury card shows for the same drawer (CashInDrawerNowAsync), so the two must not disagree.
  const r = summarizeCollections([
    shift({ openedAt: '2026-12-05T18:00:00Z', openingCash: 0, salesCash: 500, expectedCash: 500, actualCash: 500 }),
    shift({ openedAt: '2026-12-06T18:00:00Z', openingCash: 500, salesCash: 300, expectedCash: 800, actualCash: 800 }),
  ])
  assert.equal(r.inDrawer, 800)
})

test('the newest count is the drawer even when the rows arrive in another order', () => {
  const r = summarizeCollections([
    shift({ openedAt: '2026-12-06T18:00:00Z', openingCash: 500, expectedCash: 800, actualCash: 800 }),
    shift({ openedAt: '2026-12-05T18:00:00Z', openingCash: 0, expectedCash: 500, actualCash: 500 }),
  ])
  assert.equal(r.inDrawer, 800)
})

test('cash the owner takes out of a closed drawer is no longer in it', () => {
  // 800 counted, then 250 taken out of that closed drawer: it holds 550, which is what the treasury pool reports.
  const r = summarizeCollections([
    shift({ openedAt: '2026-12-06T18:00:00Z', openingCash: 500, salesCash: 300, expectedCash: 800, actualCash: 800, drawnAfterClose: 250 }),
  ])
  assert.equal(r.inDrawer, 550)
  assert.equal(r.shortage, 0)
})

test('an open shift is not counted as drawer cash that a collection can take', () => {
  const r = summarizeCollections([shift({ status: 'Open', salesCash: 60, expectedCash: 60, actualCash: null })])
  assert.equal(r.inDrawer, 0)
  assert.equal(r.openDrawers, 60)
})
