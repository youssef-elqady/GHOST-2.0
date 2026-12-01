'use client'

import { zonedYmd } from '@/lib/admin-format'
import { useState } from 'react'
import { CalendarCheck, CalendarX } from 'lucide-react'
import { useLoad } from '@/components/admin-common'
import { getCurrentBusinessDay, openBusinessDay } from '@/lib/ghost-api'
import { ErrorDetails } from '@/components/error-details'
import { rawErrorDetails } from '@/lib/error-details'

/** A business day may span midnight while its last shift is still open. */
export function AdminBusinessDay({ token, timezone }: { token: string; timezone: string }) {
  const today = () => {
    const z = zonedYmd(new Date(), timezone)
    return `${z.y}-${String(z.m).padStart(2, '0')}-${String(z.d).padStart(2, '0')}`
  }
  const [tick, setTick] = useState(0)
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')
  const [errorDetails, setErrorDetails] = useState<string | undefined>()
  const state = useLoad(() => getCurrentBusinessDay(token), [token, tick])
  async function open() {
    setBusy(true); setError(''); setErrorDetails(undefined)
    try { await openBusinessDay(token, today()); setTick((t) => t + 1) }
    catch (e) { setError(e instanceof Error ? e.message : 'تعذر فتح يوم العمل.'); setErrorDetails(rawErrorDetails(e)) }
    finally { setBusy(false) }
  }
  if (state.loading) return null
  const day = state.data
  const previousDay = !!day && day.businessDate.slice(0, 10) < today()
  return <section className={`ui-card ui-card--padded bd-card ${day ? 'is-open' : 'is-closed'}`} aria-label="يوم العمل" data-testid="business-day">
    <div className="bd-icon">{day ? <CalendarCheck size={22} /> : <CalendarX size={22} />}</div>
    <div className="bd-text">
      <strong>{day ? (previousDay ? 'يوم عمل سابق ما زال مفتوحًا' : 'يوم العمل مفتوح') : 'لا يوجد يوم عمل مفتوح'}</strong>
      <p>{day ? `تاريخ يوم العمل ${new Date(day.businessDate).toLocaleDateString('ar-EG-u-nu-latn', { dateStyle: 'full', timeZone: 'UTC' })}. ${previousDay ? 'يبدأ يوم جديد عند فتح أول شيفت اليوم، بعد إغلاق أي شيفت قديمة. تغيير التاريخ وحده لا يغلق الشيفت.' : 'يمكن للموظفين فتح الشيفتات.'}` : 'يُفتح يوم العمل تلقائيًا مع أول شيفت، أو يمكنك فتحه الآن.'}</p>
      {error && <p role="alert" className="admin-login-error">{error}<ErrorDetails text={errorDetails} /></p>}
    </div>
    {!day && <button type="button" className="primary-button" disabled={busy} onClick={() => void open()}>{busy ? 'جارٍ الفتح…' : 'فتح يوم عمل اليوم'}</button>}
  </section>
}
