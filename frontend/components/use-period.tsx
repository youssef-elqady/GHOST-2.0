'use client'

import { useState } from 'react'
import { PeriodControl } from '@/components/period-control'
import { rangeFor, type PeriodPreset } from '@/lib/period'
import { zonedMidnight, zonedYmd, type DigitMode } from '@/lib/admin-format'

const pad = (n: number) => String(n).padStart(2, '0')
/** Calendar day on the venue's clock, so the range matches how the server groups days. */
export const venueDay = (at: Date, timezone: string) => { const z = zonedYmd(at, timezone); return `${z.y}-${pad(z.m)}-${pad(z.d)}` }
export const dayStart = (d: string, timezone: string) => { const [y, m, day] = d.split('-').map(Number); return zonedMidnight(y, m, day, timezone).toISOString() }
export const dayEnd = (d: string, timezone: string) => { const [y, m, day] = d.split('-').map(Number); return zonedMidnight(y, m, day + 1, timezone).toISOString() }

/**
 * One period control for every money screen (owner, 13 Dec 2026), and the screen opens on TODAY. It lives here rather
 * than in one page so the reports and the profit screens cannot drift into two different meanings of "last week".
 */
export function useRange(timezone: string, digits: DigitMode) {
  const today = () => venueDay(new Date(), timezone)
  const [preset, setPreset] = useState<PeriodPreset>('today')
  const [from, setFrom] = useState(today)
  const [to, setTo] = useState(today)
  const pick = (next: PeriodPreset) => {
    setPreset(next)
    if (next === 'custom') return
    const range = rangeFor(next, venueDay(new Date(), timezone))
    setFrom(range.from)
    setTo(range.to)
  }
  const valid = !!from && !!to && to >= from
  const picker = <PeriodControl preset={preset} from={from} to={to} timezone={timezone} digits={digits} onPreset={pick} onFrom={setFrom} onTo={setTo} invalid={!valid} />
  return {
    picker,
    valid,
    preset,
    from,
    to,
    rangeFrom: valid ? dayStart(from, timezone) : '',
    rangeTo: valid ? dayEnd(to, timezone) : '',
    label: `${from}_${to}`,
  }
}
