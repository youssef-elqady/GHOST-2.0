import { test } from 'node:test'
import assert from 'node:assert/strict'
import { execFileSync } from 'node:child_process'
import { fileURLToPath } from 'node:url'
import { addVenueDays, listDayDate, moneyDayWindow, venueDayStart, venueDayRange } from '../lib/venue-day.ts'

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

// Revenue follows the money day (the business day), not the calendar day. These pin the boundary the owner's
// late shifts cross: a sale after midnight belongs to the shift that is still open, and must not jump to tomorrow.
test('a sale after midnight stays in the business day the shift opened in', () => {
  const opened = { date: '2026-12-03', openedAt: '2026-12-03T18:00:00.000Z' } // 20:00 Cairo
  const now = new Date('2026-12-04T00:05:00.000Z') // 02:05 Cairo, still the same shift
  const day = moneyDayWindow(opened, now)
  assert.equal(day.from.toISOString(), '2026-12-03T18:00:00.000Z')
  assert.equal(day.to.toISOString(), '2026-12-04T01:05:00.000Z')
  const sale = new Date('2026-12-03T22:30:00.000Z') // 00:30 Cairo on the 4th
  assert.ok(sale >= day.from && sale < day.to, 'the 00:30 sale is inside the 3rd business day')
  // The next business day's window starts when that day opens, so the same sale is not in it.
  const nextDay = moneyDayWindow({ date: '2026-12-04', openedAt: '2026-12-04T18:00:00.000Z' }, now)
  assert.ok(!(sale >= nextDay.from && sale < nextDay.to), 'the 00:30 sale is not in the 4th business day')
})

test('with no business day open the money day starts at the venue midnight', () => {
  const day = moneyDayWindow({ date: '2026-12-04', openedAt: null }, new Date('2026-12-04T09:30:00.000Z'))
  assert.equal(day.from.toISOString(), '2026-12-03T22:00:00.000Z')
  assert.equal(day.to.toISOString(), '2026-12-04T10:30:00.000Z')
})

test('the previous day is the calendar day before this one started, at the same venue wall time', () => {
  const day = moneyDayWindow({ date: '2026-12-03', openedAt: '2026-12-03T18:00:00.000Z' }, new Date('2026-12-04T00:05:00.000Z'))
  assert.equal(day.previousFrom.toISOString(), '2026-12-02T18:00:00.000Z')
  assert.equal(day.previousTo.toISOString(), '2026-12-03T18:00:00.000Z')
})

// Egypt ends daylight saving at midnight on the last Thursday of October, so that day is 25 hours long. The previous
// business day starts 25 hours before, not 24: subtracting 86_400_000 put "yesterday" an hour into the current day,
// which made the "أمس" comparison wrong on the two nights a year that fall inside a late shift.
test('the previous day is 25 hours back across the autumn daylight-saving switch', () => {
  // Shift opened 20:00 Cairo on the 30th (UTC+2 by then). The 29th opened at 20:00 Cairo with UTC+3.
  const day = moneyDayWindow({ date: '2026-10-30', openedAt: '2026-10-30T18:00:00.000Z' }, new Date('2026-10-31T00:05:00.000Z'))
  assert.equal(day.previousTo.toISOString(), '2026-10-30T18:00:00.000Z')
  assert.equal(day.previousFrom.toISOString(), '2026-10-29T17:00:00.000Z')
  assert.equal((day.previousTo.getTime() - day.previousFrom.getTime()) / 3_600_000, 25)
})

test('a calendar-day step keeps the venue wall time even when the day is 23 hours long', () => {
  // New York springs forward on 2026-03-08: 20:00 on the 7th (UTC-5) plus one calendar day is 20:00 on the 8th (UTC-4).
  const before = new Date('2026-03-08T01:00:00.000Z')
  assert.equal(addVenueDays(before, 1, 'America/New_York').toISOString(), '2026-03-09T00:00:00.000Z')
  assert.equal((addVenueDays(before, 1, 'America/New_York').getTime() - before.getTime()) / 3_600_000, 23)
})
