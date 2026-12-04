'use client'

import { useCallback, useEffect, useState } from 'react'
import { answerAttendance, getAttendanceDay, type WorkerAttendanceDay } from '@/lib/api-worker-attendance'
import { formatCurrency, type DigitMode } from '@/lib/admin-format'
import { translateServerMessage } from '@/lib/server-messages'

/**
 * The day's attendance card (owner, 4 Dec 2026): one pinned item listing everyone on a day rate, answered حاضر or مجاش.
 * It only exists on a day a shift is open, it stays at the top of the screen until every person is answered, and it says
 * who answered. حاضر counts the day at that day's rate; مجاش is recorded and takes nothing away.
 */
export function WorkerAttendanceCard({ token, digits = 'western', day, title = 'حضور العمال النهاردة' }: { token: string; digits?: DigitMode; day?: string; title?: string }) {
  const [data, setData] = useState<WorkerAttendanceDay | null>(null)
  const [busy, setBusy] = useState('')
  const [error, setError] = useState('')

  const load = useCallback(async () => {
    try { setData(await getAttendanceDay(token, day)) } catch (e) { setError(translateServerMessage(e instanceof Error ? e.message : '') ?? 'تعذر تحميل الحضور.') }
  }, [token, day])

  useEffect(() => { void load() }, [load])

  async function answer(workerId: string, status: 'Present' | 'Absent') {
    setBusy(workerId); setError('')
    try { await answerAttendance(token, workerId, { status, day }); await load() }
    catch (e) { setError(translateServerMessage(e instanceof Error ? e.message : '') ?? 'تعذر تسجيل الإجابة.') }
    finally { setBusy('') }
  }

  // Nothing to ask: no shift open, or nobody on a day rate.
  if (!data || !data.shiftOpen || data.rows.length === 0) return null
  const money = (v: number) => formatCurrency(v, digits)

  return <section className="panel attendance-card" data-testid="attendance-card" aria-label={title}>
    <div className="panel-heading"><div><h2>{title}</h2><p className="subheading">كل واحد على يومية: حاضر يتحسب يوم بيوميته، ومجاش بيتسجل ومش بينقص منه حاجة.{data.unanswered > 0 ? ` فاضل ${data.unanswered}.` : ' الكل اتسجل.'}</p></div></div>
    <ul className="attendance-rows">
      {data.rows.map((row) => <li key={row.workerId} className={`attendance-row is-${row.status.toLowerCase()}`} data-testid="attendance-row" data-worker={row.name}>
        <span className="attendance-name"><strong>{row.name}</strong><small>يوميته <span data-testid="attendance-rate">{money(row.dayRate)}</span></small></span>
        {row.status === 'NotAnswered'
          ? <span className="attendance-actions">
              <button type="button" className="primary-button" disabled={busy === row.workerId} data-testid="attendance-present" onClick={() => void answer(row.workerId, 'Present')}>حاضر</button>
              <button type="button" className="admin-secondary-button" disabled={busy === row.workerId} data-testid="attendance-absent" onClick={() => void answer(row.workerId, 'Absent')}>مجاش</button>
            </span>
          : <span className="attendance-answer">
              <b data-testid="attendance-status">{row.status === 'Present' ? 'حاضر' : 'مجاش'}</b>
              {row.answeredByName ? <small>{`سجّله ${row.answeredByName}`}</small> : null}
              <button type="button" className="link-button" disabled={busy === row.workerId} data-testid="attendance-change" onClick={() => void answer(row.workerId, row.status === 'Present' ? 'Absent' : 'Present')}>{row.status === 'Present' ? 'غيّر لمجاش' : 'غيّر لحاضر'}</button>
            </span>}
      </li>)}
    </ul>
    {error && <p role="alert" className="admin-login-error" data-testid="attendance-error">{error}</p>}
  </section>
}
