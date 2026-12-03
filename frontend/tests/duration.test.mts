import assert from 'node:assert/strict'
import test from 'node:test'
import { mmss, playedSeconds } from '../lib/duration.ts'

// His 21:58 receipt: a minute of play printed as المدة 00:00 while 2.00 EGP was charged. A played segment must always
// show the time it really took, with seconds, so the charge can be read off the receipt.
test('a one-minute segment that arrives without billable seconds still shows its real length', () => {
  const seg = { billableSeconds: 0, startedAt: '2026-12-03T21:56:10.000Z', endedAt: '2026-12-03T21:57:15.000Z' }
  assert.equal(playedSeconds(seg), 65)
  assert.equal(mmss(playedSeconds(seg)), '01:05')
})

test('the server figure wins when it is there, and seconds are shown not rounded away', () => {
  assert.equal(playedSeconds({ billableSeconds: 95, startedAt: '2026-12-03T21:56:10.000Z', endedAt: '2026-12-03T21:58:00.000Z' }), 95)
  assert.equal(mmss(95), '01:35')
  assert.equal(mmss(0), '00:00')
  assert.equal(mmss(3725), '62:05')
})

test('an unfinished segment has no length yet instead of a wrong one', () => {
  assert.equal(playedSeconds({ billableSeconds: 0, startedAt: '2026-12-03T21:56:10.000Z', endedAt: null }), 0)
})
