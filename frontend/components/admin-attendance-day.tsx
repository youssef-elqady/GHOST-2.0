'use client'

import { useState } from 'react'
import { Button } from '@/components/ui/button'
import { answerAttendance, getAttendanceDay, getAttendanceRates, moveAttendance, type WorkerAttendanceDay } from '@/lib/api-worker-attendance'
import { formatCurrency, todayYmd, type DigitMode } from '@/lib/admin-format'
import { translateServerMessage } from '@/lib/server-messages'
import { Status, useLoad } from '@/components/admin-common'
import { adminDayCardVisible } from '@/lib/attendance-card'

/**
 * The admin's own attendance day (review P1-3). The card staff see drops a person as soon as they are recorded حاضر or
 * مجاش (owner, 4 Dec 2026), so a mis-tap had no screen to correct it from: both call sites asked for the day-less card and
 * an answered row never rendered, which left the change button unreachable. This one asks for a chosen date - the same
 * rows staff answer - and lists what was recorded, with the change action next to each answered person.
 * Owner (5 Dec 2026): staff record حاضر or مجاش; the admin views and corrects. A person nobody answered on the open day
 * shows "waiting for staff" and no button. Exception (23:15 the same night): a passed day with no answer can be added here.
 */
export function AdminAttendanceDay({ token, digits, timezone }: { token: string; digits: DigitMode; timezone: string }) {
  const [day, setDay] = useState(() => todayYmd(timezone))
  const [tick, setTick] = useState(0)
  const [busy, setBusy] = useState('')
  const [error, setError] = useState('')
  // Owner (4 Dec 2026): one shift records one day per person, so a wrong day has no second row to add. The admin moves the
  // row itself to the day it belongs to, and the move is audited with the reason typed here.
  const [moveFor, setMoveFor] = useState('')
  const [moveDay, setMoveDay] = useState('')
  const [moveReason, setMoveReason] = useState('')
  const list = useLoad<WorkerAttendanceDay>(() => getAttendanceDay(token, day), [day, tick])
  // The card carries no wage (owner, 20 Dec 2026), so the Admin's own table reads the rates from the Admin-only read.
  const rates = useLoad(() => getAttendanceRates(token, day), [day, tick])
  const data = list.data ?? null

  async function change(workerId: string, status: 'Present' | 'Absent') {
    setBusy(workerId); setError('')
    try { await answerAttendance(token, workerId, { status, day }); setTick((t) => t + 1) }
    catch (e) { setError(translateServerMessage(e instanceof Error ? e.message : '') ?? 'تعذر تغيير الإجابة.') }
    finally { setBusy('') }
  }

  async function move(workerId: string) {
    if (!moveDay) { setError('اختار اليوم اللي هتنقل إليه.'); return }
    setBusy(workerId); setError('')
    try {
      await moveAttendance(token, workerId, { fromDay: day, toDay: moveDay, ...(moveReason.trim() ? { reason: moveReason.trim() } : {}) })
      setMoveFor(''); setMoveDay(''); setMoveReason(''); setTick((t) => t + 1)
    } catch (e) { setError(translateServerMessage(e instanceof Error ? e.message : '') ?? 'تعذر نقل اليوم.') }
    finally { setBusy('') }
  }

  const money = (v: number) => formatCurrency(v, digits)
  const rateOf = (workerId: string) => rates.data?.find((r) => r.workerId === workerId)?.dailyRate
  // Owner, 20 Dec 2026: the day rate is a second read of its own. A dash means "this person has no rate in force", so it may
  // only be printed after that read answered - a read still loading or one that failed is not the same fact, and printing the
  // dash for it tells the Admin there is no rate when nobody knows.
  const rateCell = (workerId: string) => {
    if (rates.loading) return <span data-testid="admin-attendance-rate-loading" aria-label="جارٍ تحميل اليومية">…</span>
    if (rates.error) return <span data-testid="admin-attendance-rate-unknown" aria-label="اليومية مش متاحة" />
    const rate = rateOf(workerId)
    return rate != null ? money(rate) : '—'
  }
  const statusLabel = (status: string) => status === 'Present' ? 'حاضر' : status === 'Absent' ? 'مجاش' : 'لسه ما اتسجلش'

  // Owner, 12 Dec 2026: the card is for the people paid by the day, and a venue with none of them shows no card instead
  // of an empty one. Cashiers never reach this table: their attendance is the shifts they opened.
  // A failed load keeps the panel so the error is visible; only a loaded day with nobody on a day rate hides it.
  if (!list.loading && data && !adminDayCardVisible(data)) return null

  return <section className="panel" data-testid="admin-attendance-day" aria-label="حضور يوم">
    <div className="panel-heading"><div><h2>حضور يوم</h2><p className="subheading">اختار اليوم وشوف اللي اتسجل. حاضر يتحسب بيوميته، ومجاش بيتسجل ومش بينقص منه حاجة.</p></div></div>
    <div className="admin-table-tools no-print">
      <label>اليوم<input type="date" value={day} max={todayYmd(timezone)} onChange={(e) => setDay(e.target.value)} aria-label="اليوم" /></label>
    </div>
    {error && <p role="alert" className="admin-login-error" data-testid="admin-attendance-error">{error}</p>}
    <Status loading={list.loading} error={list.error} errorDetails={list.errorDetails} />
    {rates.error && <p role="alert" className="admin-login-error" data-testid="admin-attendance-rates-error">
      تعذر تحميل اليومية، فالعمود فاضي مش «مفيش يومية». <button type="button" className="link-button" data-testid="admin-attendance-rates-retry" onClick={() => setTick((t) => t + 1)}>حاول تاني</button>
    </p>}
    {list.loading
      ? null
      : !data || data.rows.length === 0
        ? <p className="subheading" data-testid="admin-attendance-empty">مفيش حد على يومية في اليوم ده.</p>
        : <div className="record-table-wrap"><table className="record-table" aria-label="حضور اليوم">
            <thead><tr><th scope="col">الاسم</th><th scope="col">اليومية</th><th scope="col">الحالة</th><th scope="col">سجّله</th><th scope="col">إجراء</th></tr></thead>
            <tbody>{data.rows.map((row) => <tr key={row.workerId} data-testid="admin-attendance-day-row" data-worker={row.name}>
              <td><strong>{row.name}</strong></td>
              <td className="num" data-testid="admin-attendance-day-rate">{rateCell(row.workerId)}</td>
              <td data-testid="admin-attendance-day-status">{statusLabel(row.status)}</td>
              <td>{row.answeredByName ?? '—'}</td>
              <td className="rec-actions">
                {row.status === 'NotAnswered'
                  ? (day < todayYmd(timezone)
                      // Owner (5 Dec 2026 23:15): a day that has passed with no answer is the admin's to add. The open day waits for staff.
                      ? <>
                          <Button size="sm" variant="secondary" disabled={busy === row.workerId} data-testid="admin-attendance-add-present" onClick={() => void change(row.workerId, 'Present')}>حاضر</Button>
                          <Button size="sm" variant="secondary" disabled={busy === row.workerId} data-testid="admin-attendance-add-absent" onClick={() => void change(row.workerId, 'Absent')}>مجاش</Button>
                        </>
                      : <span className="subheading" data-testid="admin-attendance-await-staff">في انتظار الستاف</span>)
                  : <>
                      <Button size="sm" variant="secondary" disabled={busy === row.workerId} data-testid="admin-attendance-day-change" onClick={() => void change(row.workerId, row.status === 'Present' ? 'Absent' : 'Present')}>{row.status === 'Present' ? 'غيّر لمجاش' : 'غيّر لحاضر'}</Button>
                      {moveFor === row.workerId ? (
                        <span className="calm-device-fields" data-testid="admin-attendance-move-form">
                          <input type="date" value={moveDay} max={todayYmd(timezone)} onChange={(e) => setMoveDay(e.target.value)} aria-label="اليوم اللي هتنقل إليه" />
                          <input value={moveReason} onChange={(e) => setMoveReason(e.target.value)} maxLength={500} placeholder="سبب النقل (اختياري)" aria-label="سبب النقل" />
                          <Button size="sm" disabled={busy === row.workerId} data-testid="admin-attendance-move-confirm" onClick={() => void move(row.workerId)}>نقل</Button>
                          <Button size="sm" variant="secondary" onClick={() => { setMoveFor(''); setMoveDay(''); setMoveReason('') }}>رجوع</Button>
                        </span>
                      ) : <Button size="sm" variant="secondary" disabled={busy === row.workerId} data-testid="admin-attendance-move" onClick={() => { setMoveFor(row.workerId); setMoveDay(''); setMoveReason('') }}>نقل ليوم آخر</Button>}
                    </>}
              </td>
            </tr>)}</tbody>
          </table></div>}
  </section>
}
