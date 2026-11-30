'use client'

import { useState } from 'react'
import { CalendarCheck, CalendarX } from 'lucide-react'
import { useLoad } from '@/components/admin-common'
import { getCurrentBusinessDay, getVenueToday, openBusinessDay } from '@/lib/ghost-api'
import { ErrorDetails } from '@/components/error-details'
import { rawErrorDetails } from '@/lib/error-details'

/** A business day may span midnight while its last shift is still open. The venue's date comes from the server (one Cairo clock), never from the browser's clock or display time zone. */
export function AdminBusinessDay({ token }: { token: string }) {
  const [tick, setTick] = useState(0)
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')
  const [errorDetails, setErrorDetails] = useState<string | undefined>()
  const state = useLoad(
    () => Promise.all([getCurrentBusinessDay(token), getVenueToday(token)]),
    [token, tick])
  async function open(venueToday: string) {
    setBusy(true); setError(''); setErrorDetails(undefined)
    try { await openBusinessDay(token, venueToday); setTick((t) => t + 1) }
    catch (e) { setError(e instanceof Error ? e.message : 'تعذر فتح يوم العمل.'); setErrorDetails(rawErrorDetails(e)) }
    finally { setBusy(false) }
  }
  if (state.loading || state.error || !state.data) return null
  const [day, venue] = state.data
  const previousDay = !!day && day.businessDate.slice(0, 10) < venue.date
  return <section className={`ui-card ui-card--padded bd-card ${day ? 'is-open' : 'is-closed'}`} aria-label="يوم العمل" data-testid="business-day">
    <div className="bd-icon">{day ? <CalendarCheck size={22} /> : <CalendarX size={22} />}</div>
    <div className="bd-text">
      <strong>{day ? (previousDay ? 'يوم عمل سابق ما زال مفتوحًا' : 'يوم العمل مفتوح') : 'لا يوجد يوم عمل مفتوح'}</strong>
      <p>{day ? `تاريخ يوم العمل ${new Date(day.businessDate).toLocaleDateString('ar-EG-u-nu-latn', { dateStyle: 'full', timeZone: 'UTC' })}. ${previousDay ? 'يبدأ يوم جديد عند فتح أول شيفت اليوم، بعد إغلاق أي شيفت قديمة. تغيير التاريخ وحده لا يغلق الشيفت.' : 'يمكن للموظفين فتح الشيفتات.'}` : 'يُفتح يوم العمل تلقائيًا مع أول شيفت، أو يمكنك فتحه الآن.'}</p>
      {error && <p role="alert" className="admin-login-error">{error}<ErrorDetails text={errorDetails} /></p>}
    </div>
    {!day && <button type="button" className="primary-button" disabled={busy} onClick={() => void open(venue.date)}>{busy ? 'جارٍ الفتح…' : 'فتح يوم عمل اليوم'}</button>}
  </section>
}
