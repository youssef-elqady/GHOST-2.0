'use client'

import { useState } from 'react'
import { CalendarCheck, CalendarX } from 'lucide-react'
import { useLoad } from '@/components/admin-common'
import { getCurrentBusinessDay, openBusinessDay } from '@/lib/ghost-api'

const today = () => { const d = new Date(); return `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, '0')}-${String(d.getDate()).padStart(2, '0')}` }

/** Shows whether a business day is open. Only the admin can open one; staff cannot open a shift without it. */
export function AdminBusinessDay({ token }: { token: string }) {
  const [tick, setTick] = useState(0)
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')
  const state = useLoad(() => getCurrentBusinessDay(token), [token, tick])
  async function open() {
    setBusy(true); setError('')
    try { await openBusinessDay(token, today()); setTick((t) => t + 1) }
    catch (e) { setError(e instanceof Error ? e.message : 'تعذر فتح يوم العمل.') }
    finally { setBusy(false) }
  }
  if (state.loading) return null
  const day = state.data
  return <section className={`ui-card ui-card--padded bd-card ${day ? 'is-open' : 'is-closed'}`} aria-label="يوم العمل" data-testid="business-day">
    <div className="bd-icon">{day ? <CalendarCheck size={22} /> : <CalendarX size={22} />}</div>
    <div className="bd-text">
      <strong>{day ? 'يوم العمل مفتوح' : 'لا يوجد يوم عمل مفتوح'}</strong>
      <p>{day ? `تاريخ يوم العمل ${new Date(day.businessDate).toLocaleDateString('ar-EG-u-nu-latn', { dateStyle: 'full' })}. يمكن للموظفين فتح الشيفتات.` : 'لا يستطيع الموظفون فتح شيفت قبل فتح يوم العمل.'}</p>
      {error && <p role="alert" className="admin-login-error">{error}</p>}
    </div>
    {!day && <button type="button" className="primary-button" disabled={busy} onClick={() => void open()}>{busy ? 'جارٍ الفتح…' : 'فتح يوم عمل اليوم'}</button>}
  </section>
}
