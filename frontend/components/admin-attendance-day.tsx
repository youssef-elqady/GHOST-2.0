'use client'

import { useState } from 'react'
import { Button } from '@/components/ui/button'
import { answerAttendance, getAttendanceDay, type WorkerAttendanceDay } from '@/lib/api-worker-attendance'
import { formatCurrency, todayYmd, type DigitMode } from '@/lib/admin-format'
import { translateServerMessage } from '@/lib/server-messages'
import { Status, useLoad } from '@/components/admin-common'

/**
 * The admin's own attendance day (review P1-3). The card staff see drops a person as soon as they are recorded حاضر or
 * مجاش (owner, 4 Dec 2026), so a mis-tap had no screen to correct it from: both call sites asked for the day-less card and
 * an answered row never rendered, which left the change button unreachable. This one asks for a chosen date - the same
 * rows staff answer - and lists what was recorded, with the change action next to each answered person.
 */
export function AdminAttendanceDay({ token, digits, timezone }: { token: string; digits: DigitMode; timezone: string }) {
  const [day, setDay] = useState(() => todayYmd(timezone))
  const [tick, setTick] = useState(0)
  const [busy, setBusy] = useState('')
  const [error, setError] = useState('')
  const list = useLoad<WorkerAttendanceDay>(() => getAttendanceDay(token, day), [day, tick])
  const data = list.data ?? null

  async function change(workerId: string, status: 'Present' | 'Absent') {
    setBusy(workerId); setError('')
    try { await answerAttendance(token, workerId, { status, day }); setTick((t) => t + 1) }
    catch (e) { setError(translateServerMessage(e instanceof Error ? e.message : '') ?? 'تعذر تغيير الإجابة.') }
    finally { setBusy('') }
  }

  const money = (v: number) => formatCurrency(v, digits)
  const statusLabel = (status: string) => status === 'Present' ? 'حاضر' : status === 'Absent' ? 'مجاش' : 'لسه ما اتسجلش'

  return <section className="panel" data-testid="admin-attendance-day" aria-label="حضور يوم">
    <div className="panel-heading"><div><h2>حضور يوم</h2><p className="subheading">اختار اليوم وشوف اللي اتسجل. حاضر يتحسب بيوميته، ومجاش بيتسجل ومش بينقص منه حاجة.</p></div></div>
    <div className="admin-table-tools no-print">
      <label>اليوم<input type="date" value={day} max={todayYmd(timezone)} onChange={(e) => setDay(e.target.value)} aria-label="اليوم" /></label>
    </div>
    {error && <p role="alert" className="admin-login-error" data-testid="admin-attendance-error">{error}</p>}
    <Status loading={list.loading} error={list.error} errorDetails={list.errorDetails} />
    {list.loading
      ? null
      : !data || data.rows.length === 0
        ? <p className="subheading" data-testid="admin-attendance-empty">مفيش حد على يومية في اليوم ده.</p>
        : <div className="record-table-wrap"><table className="record-table" aria-label="حضور اليوم">
            <thead><tr><th scope="col">الاسم</th><th scope="col">اليومية</th><th scope="col">الحالة</th><th scope="col">سجّله</th><th scope="col">إجراء</th></tr></thead>
            <tbody>{data.rows.map((row) => <tr key={row.workerId} data-testid="admin-attendance-day-row" data-worker={row.name}>
              <td><strong>{row.name}</strong></td>
              <td className="num">{money(row.dayRate)}</td>
              <td data-testid="admin-attendance-day-status">{statusLabel(row.status)}</td>
              <td>{row.answeredByName ?? '—'}</td>
              <td className="rec-actions">
                {row.status === 'NotAnswered'
                  ? <>
                      <Button size="sm" variant="secondary" disabled={busy === row.workerId} onClick={() => void change(row.workerId, 'Present')}>حاضر</Button>
                      <Button size="sm" variant="secondary" disabled={busy === row.workerId} onClick={() => void change(row.workerId, 'Absent')}>مجاش</Button>
                    </>
                  : <Button size="sm" variant="secondary" disabled={busy === row.workerId} data-testid="admin-attendance-day-change" onClick={() => void change(row.workerId, row.status === 'Present' ? 'Absent' : 'Present')}>{row.status === 'Present' ? 'غيّر لمجاش' : 'غيّر لحاضر'}</Button>}
              </td>
            </tr>)}</tbody>
          </table></div>}
  </section>
}
