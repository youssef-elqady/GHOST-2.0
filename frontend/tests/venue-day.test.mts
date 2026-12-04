import { test } from 'node:test'
import assert from 'node:assert/strict'
import { execFileSync } from 'node:child_process'
import { fileURLToPath } from 'node:url'
import { listDayDate, venueDayStart, venueDayRange } from '../lib/venue-day.ts'

// The venue is one clock: Cairo. These pin the instants the server's date turns into, including the machine-timezone
// case that used to break (a PC in another OS timezone took its own midnight instead of the venue's).

test('a winter venue date starts at Cairo midnight (UTC+2)', () => {
  assert.equal(venueDayStart('2026-12-04').toISOString(), '2026-12-03T22:00:00.000Z')
})

test('a summer venue date follows Egypt daylight saving (UTC+3)', () => {
  assert.equal(venueDayStart('2026-07-04').toISOString(), '2026-07-03T21:00:00.000Z')
})

test('a full timestamp from the server is accepted, only the date part is used', () => {
  assert.equal(venueDayStart('2026-12-04T00:00:00').toISOString(), '2026-12-03T22:00:00.000Z')
})

test('the range runs from the venue day start to now plus slack', () => {
  const now = new Date('2026-12-04T09:30:00.000Z')
  assert.deepEqual(venueDayRange('2026-12-04', now), { from: '2026-12-03T22:00:00.000Z', to: '2026-12-04T10:30:00.000Z' })
})

test('a bad date is refused instead of silently becoming 1970', () => {
  assert.throws(() => venueDayStart('not-a-date'))
})

test('the boundary is the venue midnight even when the machine is in another timezone', () => {
  const modulePath = fileURLToPath(new URL('../lib/venue-day.ts', import.meta.url))
  const code = `import { venueDayStart } from ${JSON.stringify(modulePath)}; process.stdout.write(venueDayStart('2026-12-04').toISOString())`
  const out = execFileSync(process.execPath, ['--experimental-strip-types', '--input-type=module', '-e', code], {
    env: { ...process.env, TZ: 'America/New_York' },
    encoding: 'utf8',
  })
  assert.equal(out.trim(), '2026-12-03T22:00:00.000Z')
})

test('the business day wins over the calendar date, and the venue date is the fallback', () => {
  // A shift opened 20:00 on the 3rd and is still running at 00:30 on the 4th: the drink belongs to the 3rd.
  assert.equal(listDayDate('2026-12-03T00:00:00', '2026-12-04'), '2026-12-03')
  assert.equal(listDayDate('2026-12-03', '2026-12-04'), '2026-12-03')
  // No business day open yet: the venue's own date.
  assert.equal(listDayDate(null, '2026-12-04'), '2026-12-04')
  assert.equal(listDayDate(undefined, '2026-12-04'), '2026-12-04')
  // The instant the chosen date turns into is still the venue midnight.
  assert.equal(venueDayStart(listDayDate('2026-12-03', '2026-12-04')).toISOString(), '2026-12-02T22:00:00.000Z')
})
