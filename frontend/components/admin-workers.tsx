'use client'

import { useState } from 'react'
import { PageHeader } from '@/components/ui/page-header'
import { DateField, MonthField } from '@/components/date-field'
import { formatClock, formatDayTime } from '@/lib/dates'
import { openShiftNote } from '@/lib/work-hours'
import { Button } from '@/components/ui/button'
import { Empty } from '@/components/ui/empty'
import { Status, useLoad } from '@/components/admin-common'
import { ErrorDetails } from '@/components/error-details'
import { useToast } from '@/components/toast'
import { useConfirm } from '@/components/confirm-dialog'
import { formatCurrency, todayYmd, type DigitMode } from '@/lib/admin-format'
import { createWorker, deactivateWorker, renameWorker, getWorkerBalances, listWorkerEntries, setWorkerDays, setWorkerWage, type WorkerEntry } from '@/lib/api-v2'
import { setWorkerDayRate } from '@/lib/api-worker-attendance'
import { WorkerAttendanceCard } from '@/components/worker-attendance-card'
import { AdminAttendanceDay } from '@/components/admin-attendance-day'
import { listUsers, type ApiUser } from '@/lib/ghost-api'
import { foldName } from '@/lib/customer-search'
import { useEffect } from 'react'
import { ChevronDown } from 'lucide-react'
import { parseMoney } from '@/lib/money'
import { rawErrorDetails } from '@/lib/error-details'

type Props = { token: string; digits: DigitMode; timezone: string }

/** Workers who take cash from the drawer. The daily wage and the balance exist only on this admin page. balance = wage x days worked - withdrawn, for the chosen month. */
export function AdminWorkers({ token, digits, timezone }: Props) {
  const [month, setMonth] = useState(() => todayYmd(timezone).slice(0, 7))
  const [tick, setTick] = useState(0)
  const [wage, setWage] = useState<Record<string, string>>({})
  const [dayRate, setDayRate] = useState<Record<string, string>>({})
  const [names, setNames] = useState<Record<string, string>>({})
  const [days, setDays] = useState<Record<string, string>>({})
  const [newName, setNewName] = useState('')
  const [newUser, setNewUser] = useState('')
  const [staff, setStaff] = useState<ApiUser[]>([])
  const [open, setOpen] = useState('')
  const [entries, setEntries] = useState<WorkerEntry[] | null>(null)
  const [busy, setBusy] = useState('')
  const [error, setError] = useState('')
  const [errorDetails, setErrorDetails] = useState<string | undefined>()
  const toast = useToast()
  const confirm = useConfirm()
  const list = useLoad(() => getWorkerBalances(token, month), [month, tick, token])
  const m = (v: number) => formatCurrency(v, digits)
  useEffect(() => { let live = true; listUsers(token, { role: 'Staff', isActive: true, pageSize: 100 }).then((r) => { if (live) setStaff(Array.isArray(r?.items) ? r.items : []) }).catch(() => { if (live) setStaff([]) }); return () => { live = false } }, [token])
  const nameTaken = (list.data ?? []).some((w) => foldName(w.name) === foldName(newName))
  function addPerson() {
    const name = newName.trim()
    if (!name || nameTaken) return
    void run('add', `تمت إضافة ${name}`, async () => { await createWorker(token, { name, ...(newUser ? { linkedUserId: newUser } : {}) }); setNewName(''); setNewUser('') })
  }
  async function toggle(id: string) {
    if (open === id) { setOpen(''); return }
    setOpen(id); setEntries(null)
    try { setEntries(await listWorkerEntries(token, id, month)) } catch (e) { setError(e instanceof Error ? e.message : 'تعذر التحميل.'); setErrorDetails(rawErrorDetails(e)); setEntries([]) }
  }

  async function run(id: string, ok: string, call: () => Promise<unknown>) {
    setBusy(id); setError(''); setErrorDetails(undefined)
    try { await call(); toast.success(ok); setTick((t) => t + 1) }
    catch (e) { setError(e instanceof Error ? e.message : 'تعذر الحفظ.'); setErrorDetails(rawErrorDetails(e)) }
    finally { setBusy('') }
  }
  function saveWage(id: string, name: string) {
    const v = parseMoney(wage[id] ?? '')
    if (!Number.isFinite(v) || v < 0) { setError('اكتب مرتبًا شهريًا صحيحًا.'); return }
    void run(id + 'w', `مرتب ${name} الشهري الآن ${m(v)}`, async () => { await setWorkerWage(token, id, { monthlySalary: v, effectiveFrom: todayYmd(timezone) }); setWage((d) => { const n = { ...d }; delete n[id]; return n }) })
  }
  function saveName(id: string) {
    const name = (names[id] ?? '').trim()
    if (!name) return
    void run(id + 'n', 'اتحفظ الاسم الجديد.', async () => { await renameWorker(token, id, name); setNames((d) => { const n = { ...d }; delete n[id]; return n }) })
  }

  function saveDayRate(id: string, name: string) {
    const v = parseMoney(dayRate[id] ?? '')
    if (!Number.isFinite(v) || v <= 0) { setError('اكتب يومية صحيحة أكبر من صفر.'); return }
    void run(id + 'r', `يومية ${name} بقت ${m(v)} من النهاردة`, async () => { await setWorkerDayRate(token, id, { dailyRate: v, effectiveFrom: todayYmd(timezone) }); setDayRate((d) => { const n = { ...d }; delete n[id]; return n }) })
  }

  function saveDays(id: string, name: string) {
    const raw = (days[id] ?? '').trim()
    const v = Number(raw)
    if (raw === '' || !Number.isInteger(v) || v < 0 || v > 31) { setError('أيام العمل رقم صحيح من 0 إلى 31.'); return }
    void run(id + 'd', `تم حفظ ${v} يوم عمل لـ ${name}`, async () => { await setWorkerDays(token, id, { month, daysWorked: v }); setDays((d) => { const n = { ...d }; delete n[id]; return n }) })
  }

  return <div className="admin-page-content">
    <PageHeader title="العاملون والمسحوبات" description="المستحق = المرتب الشهري ÷ 30 × عدد الشيفتات (الشيفت = 12 ساعة فتح كاشير)، أو اليومية × أيام الحضور. الرصيد = المستحق − ما سحبه من الدرج في الشهر. هذه الصفحة للأدمن فقط." />
    <WorkerAttendanceCard token={token} digits={digits} />
    <AdminAttendanceDay token={token} digits={digits} timezone={timezone} />
    <form className="panel worker-add" aria-label="إضافة شخص" onSubmit={(e) => { e.preventDefault(); addPerson() }}>
      <h3>إضافة شخص</h3>
      <p className="subheading">الأدمن وحده يضيف الأسماء. الموظف يختار منها فقط عند تسجيل السحب.</p>
      <label>الاسم<input value={newName} onChange={(e) => setNewName(e.target.value)} maxLength={100} aria-label="اسم الشخص" /></label>
      <label>حساب موظف (اختياري)<select value={newUser} onChange={(e) => setNewUser(e.target.value)} aria-label="حساب الموظف"><option value="">عامل بدون حساب</option>{staff.map((u) => <option key={u.id} value={u.id}>{u.fullName}</option>)}</select></label>
      <Button type="submit" size="sm" disabled={busy === 'add' || !newName.trim() || nameTaken}>إضافة</Button>
      {nameTaken && newName.trim() !== '' && <p className="modal-note">هذا الاسم موجود بالفعل.</p>}
    </form>
    <div className="admin-table-tools no-print"><MonthField label="الشهر" ariaLabel="الشهر" value={month} digits={digits} onChange={setMonth} /></div>
    {error && <p role="alert" className="admin-login-error">{error}<ErrorDetails text={errorDetails} /></p>}
    <Status loading={list.loading} error={list.error} errorDetails={list.errorDetails} />
    {list.data && (list.data.length === 0 ? <Empty title="لا يوجد أشخاص" description="أضف الاسم من النموذج أعلاه." /> : list.data.map((w) => <div key={w.workerId} className="worker-card ui-card" data-testid="worker-card">
      <button type="button" className="worker-head" aria-expanded={open === w.workerId} aria-controls={`worker-${w.workerId}`} onClick={() => void toggle(w.workerId)}><ChevronDown className="worker-chevron" aria-hidden="true" size={18} /><strong>{w.name}</strong>{w.isStaffAccount && <span className="worker-tag">موظف</span>}{w.hasOpenShift && <span className="worker-tag" data-testid="worker-open-shift">شيفت جاري</span>}<span className={`worker-balance ${w.balance < 0 ? 'is-negative' : ''}`} data-testid="worker-balance">{w.balance < 0 ? 'عليه ' : 'له '}<b className="admin-mono">{m(Math.abs(w.balance))}</b></span></button>
      {open === w.workerId && <div id={`worker-${w.workerId}`} className="worker-body">
      <dl className="calm-detail-list worker-figures">
        <div><dt>المرتب الشهري</dt><dd className="admin-mono">{w.monthlySalary === null ? 'غير محدد' : m(w.monthlySalary)}</dd></div>
        {w.shiftsFromCashier && <div><dt>ساعات فتح الكاشير</dt><dd className="admin-mono" data-testid="worker-hours">{w.hoursOpen}</dd></div>}
        <div><dt>{w.shiftsFromCashier ? 'الشيفتات (تقريبًا)' : 'الشيفتات (أيام أدخلتها)'}</dt><dd className="admin-mono" data-testid="worker-shifts">{w.shifts}</dd></div>
        <div><dt>اليومية</dt><dd className="admin-mono" data-testid="worker-day-rate">{w.dayRate == null ? 'غير محددة' : m(w.dayRate)}</dd></div>
        {w.dayRate != null && <div><dt>أيام الحضور</dt><dd className="admin-mono" data-testid="worker-days-present">{w.daysPresent}</dd></div>}
        <div><dt>المستحق</dt><dd className="admin-mono">{m(w.earned)}</dd></div>
        {w.hasOpenShift && <div><dt>الشيفت</dt><dd data-testid="worker-open-shift-note">{openShiftNote(w.hasOpenShift, w.openShiftStartedAt, (iso) => formatClock(iso, timezone, digits))}</dd></div>}
        <div><dt>المسحوب</dt><dd className="admin-mono">{m(w.withdrawn)}</dd></div>
      </dl>
      {open === w.workerId && (entries === null ? <p className="subheading">جارٍ التحميل…</p> : entries.length === 0 ? <p className="subheading">لا توجد سحوبات في هذا الشهر.</p> : <div className="record-table-wrap"><table className="record-table" aria-label="سحوبات الشهر">
        <thead><tr><th scope="col">المبلغ</th><th scope="col">الوقت</th><th scope="col">الكاشير</th><th scope="col">ملاحظة</th><th scope="col">السبب</th></tr></thead>
        <tbody>{entries.map((x) => <tr key={x.id}>
          <td className="admin-mono">{x.isReversal ? '−' : ''}{m(Math.abs(x.amount))}{x.isReversal ? ' (إلغاء سحب)' : x.isReversed ? ' (ملغي)' : ''}</td>
          <td className="num">{formatDayTime(x.createdAt, timezone, digits)}</td>
          <td>{x.cashierName || '—'}</td>
          <td className="rec-note">{x.note || '—'}</td>
          <td className="rec-note">{x.reason || '—'}</td>
        </tr>)}</tbody>
      </table></div>)}
      <div className="worker-edit">
        <input placeholder="اسم جديد" value={names[w.workerId] ?? ''} onChange={(e) => setNames((d) => ({ ...d, [w.workerId]: e.target.value }))} maxLength={100} aria-label={`اسم جديد لـ ${w.name}`} />
        <Button size="sm" variant="secondary" disabled={busy === w.workerId + 'n' || !(names[w.workerId] ?? '').trim() || (names[w.workerId] ?? '').trim() === w.name} onClick={() => saveName(w.workerId)}>حفظ الاسم</Button>
        <input inputMode="decimal" dir="ltr" placeholder="مرتب شهري جديد" value={wage[w.workerId] ?? ''} onChange={(e) => setWage((d) => ({ ...d, [w.workerId]: e.target.value }))} aria-label={`المرتب الشهري لـ ${w.name}`} />
        <Button size="sm" variant="secondary" disabled={busy === w.workerId + 'w' || !(wage[w.workerId] ?? '').trim()} onClick={() => saveWage(w.workerId, w.name)}>حفظ المرتب</Button>
        <input inputMode="decimal" dir="ltr" placeholder="يومية جديدة" value={dayRate[w.workerId] ?? ''} onChange={(e) => setDayRate((d) => ({ ...d, [w.workerId]: e.target.value }))} aria-label={`اليومية لـ ${w.name}`} />
        <Button size="sm" variant="secondary" disabled={busy === w.workerId + 'r' || !(dayRate[w.workerId] ?? '').trim()} onClick={() => saveDayRate(w.workerId, w.name)}>حفظ اليومية</Button>
        {!w.shiftsFromCashier && (w.dayRate == null
          ? <>
              <input inputMode="numeric" dir="ltr" placeholder="أيام العمل في الشهر" value={days[w.workerId] ?? ''} onChange={(e) => setDays((d) => ({ ...d, [w.workerId]: e.target.value }))} aria-label={`أيام عمل ${w.name}`} />
              <Button size="sm" variant="secondary" disabled={busy === w.workerId + 'd' || !(days[w.workerId] ?? '').trim()} onClick={() => saveDays(w.workerId, w.name)}>حفظ الأيام</Button>
            </>
          : <p className="modal-note" data-testid="worker-day-rate-note">بياخد يومية، فالشهر بيتحسب بأيام حضوره مش بأيام بتكتبها.</p>)}
        {!w.isStaffAccount && <Button size="sm" variant="secondary" disabled={busy === w.workerId + 'x'} onClick={async () => { if (await confirm({ title: 'إخفاء', danger: true, confirmLabel: 'إخفاء', message: `إخفاء ${w.name} من القائمة؟ سجلته وفلوسه محفوظة، ولو ضفت نفس الاسم تاني بيرجع بتاريخه.` })) void run(w.workerId + 'x', `تم حذف ${w.name}`, async () => { await deactivateWorker(token, w.workerId); setOpen('') }) }}>حذف</Button>}
      </div>
      </div>}
    </div>))}
  </div>
}
