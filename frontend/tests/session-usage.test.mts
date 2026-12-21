import assert from 'node:assert/strict'
import { readFileSync } from 'node:fs'
import test from 'node:test'
import { computeUsage } from '../lib/session-usage.ts'

// Item 8 (owner, 21 Dec 2026): the play time and the money the staff screen shows must be the same figure the server
// bills. Both sides read shared/session-usage-cases.json, so this compares the screen's maths with the server's on
// identical input instead of testing each one on its own.

type Case = {
  name: string
  rate: number
  start: string
  now: string
  pauses: { from: string; to: string | null }[]
  expectedSeconds: number
  expectedCost: number
}

const cases: Case[] = JSON.parse(
  readFileSync(new URL('../../shared/session-usage-cases.json', import.meta.url), 'utf8'),
).cases

function detailOf(one: Case) {
  return {
    segments: [{
      startedAt: one.start,
      endedAt: null,
      appliedHourlyRate: one.rate,
      pauses: one.pauses.map((p) => ({ startedAt: p.from, endedAt: p.to })),
    }],
  }
}

for (const one of cases) {
  test(`the screen shows the play time the server bills: ${one.name}`, () => {
    const { seconds, cost } = computeUsage(detailOf(one), Date.parse(one.now))
    assert.equal(Math.round(seconds), one.expectedSeconds)
    assert.equal(Math.round(cost * 100) / 100, one.expectedCost)
  })
}

test('overlapping pauses are counted once, so the screen never shows less play than the server charges', () => {
  // Two pause rows over the same minutes used to be subtracted twice: the screen showed 40 minutes and 40 pounds for
  // an hour the server billed as 45. The same session, two different figures.
  const { seconds, cost } = computeUsage({
    segments: [{
      startedAt: '2026-12-20T10:00:00Z',
      endedAt: null,
      appliedHourlyRate: 60,
      pauses: [
        { startedAt: '2026-12-20T10:10:00Z', endedAt: '2026-12-20T10:20:00Z' },
        { startedAt: '2026-12-20T10:15:00Z', endedAt: '2026-12-20T10:25:00Z' },
      ],
    }],
  }, Date.parse('2026-12-20T11:00:00Z'))
  assert.equal(Math.round(seconds), 2700)
  assert.equal(Math.round(cost), 45)
})

test('a paused session shows the play it used, not the wall clock', () => {
  const { seconds, cost } = computeUsage({
    segments: [{
      startedAt: '2026-12-20T10:00:00Z',
      endedAt: null,
      appliedHourlyRate: 60,
      pauses: [{ startedAt: '2026-12-20T10:20:00Z', endedAt: null }],
    }],
  }, Date.parse('2026-12-20T12:00:00Z'))
  assert.equal(Math.round(seconds), 1200)
  assert.equal(Math.round(cost), 20)
})
