'use client'

import { useState } from 'react'
import { PageHeader } from '@/components/ui/page-header'
import { MonthField } from '@/components/date-field'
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
import { getSalaries } from '@/lib/api-expenses'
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
  const [otherOpen, setOtherOpen] = useState(false)
  const [staff, setStaff] = useState<ApiUser[]>([])
  const [open, setOpen] = useState('')
  const [entries, setEntries] = useState<WorkerEntry[] | null>(null)
  const [busy, setBusy] = useState('')
  const [error, setError] = useState('')
  const [errorDetails, setErrorDetails] = useState<string | undefined>()
  const toast = useToast()
  const confirm = useConfirm()
  const list = useLoad(() => getWorkerBalances(token, month), [month, tick, token])
  // المتبقي comes from the same source the old متبقي المرتبات block used: /api/salaries, remaining = the month's
  // salary minus what was paid in category مرتبات minus advances (category سلف + drawer purchases + drawer advances).
  // Nothing is recomputed here; the number is the server's.
  const salaries = useLoad(() => getSalaries(token, month), [month, tick, token])
  const salaryOf = (linkedUserId?: string | null) => (linkedUserId ? salaries.data?.items?.find((s) => s.staffUserId === linkedUserId) ?? null : null)
  const m = (v: number) => formatCurrency(v, digits)
  useEffect(() => { let live = true; listUsers(token, { role: 'Staff', isActive: true, pageSize: 100 }).then((r) => { if (live) setStaff(Array.isArray(r?.items) ? r.items : []) }).catch(() => { if (live) setStaff([]) }); return () => { live = false } }, [token])
  const nameTaken = (list.data ?? []).some((w) => foldName(w.name) === foldName(newName))
  const nameTakenFor = (name: string) => (list.data ?? []).some((w) => foldName(w.name) === foldName(name))
  const displayName = (u: ApiUser) => (u.fullName || u.userName || '').trim()
  // Only people who are not on the list yet: an employee who already has a row here needs nothing added.
  const addableStaff = staff.filter((u) => { const name = displayName(u); return name !== '' && !nameTakenFor(name) })
  function addEmployee() {
    const picked = staff.find((u) => u.id === newUser)
    const name = picked ? displayName(picked) : ''
    if (!picked || name === '') { setError('اختر الموظف من القائمة.'); return }
    if (nameTakenFor(name)) { setError(`فيه شخص بالاسم ده في القائمة: ${name}`); return }
    void run('add', `تمت إضافة ${name}`, async () => { await createWorker(token, { name, linkedUserId: picked.id }); setNewUser('') })
  }
  function addPerson() {
    const name = newName.trim()
    if (!name || nameTaken) return
    void run('add', `تمت إضافة ${name}`, async () => { await createWorker(token, { name }); setNewName('') })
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
    <p className="subheading" data-testid="worker-attendance-source">الحضور وساعات العمل بتتسجل في صفحة «الحضور وساعات العمل»، والصفحة دي بتجمع النتيجة بس.</p>
    <div className="workers-top">
    <WorkerAttendanceCard token={token} digits={digits} />
    <AdminAttendanceDay token={token} digits={digits} timezone={timezone} />
    <form className="panel worker-add" aria-label="إضافة شخص" onSubmit={(e) => { e.preventDefault(); addEmployee() }}>
      <h3>إضافة شخص</h3>
      <p className="subheading">الموظف له حساب: اختاره من القائمة والاسم بيتكتب لوحده. الاسم المكتوب بإيدك لحاجة واحدة بس: حد بياخد من الدرج وملوش حساب موظف.</p>
      <div className="worker-add-primary">
        <label>الموظف<select value={newUser} onChange={(e) => setNewUser(e.target.value)} aria-label="الموظف"><option value="">اختر الموظف من القائمة</option>{addableStaff.map((u) => <option key={u.id} value={u.id}>{displayName(u)}</option>)}</select></label>
        <Button type="submit" size="sm" disabled={busy === 'add' || !newUser}>إضافة الموظف</Button>
        {staff.length > 0 && addableStaff.length === 0 && <p className="modal-note">كل الموظفين اللي لهم حساب موجودين في القائمة تحت بالفعل.</p>}
      </div>
      <button type="button" className="worker-add-switch" aria-expanded={otherOpen} onClick={() => setOtherOpen((v) => !v)}>
        {otherOpen ? 'مش محتاجه؟ اختار من الموظفين بدل الاسم' : 'شخص مش من الموظفين؟ اكتب الاسم بنفسك'}
      </button>
      {otherOpen && <div className="worker-add-other">
        <label>الاسم<input value={newName} onChange={(e) => setNewName(e.target.value)} maxLength={100} aria-label="اسم الشخص" /></label>
        <Button type="button" size="sm" variant="secondary" disabled={busy === 'add' || !newName.trim() || nameTaken} onClick={addPerson}>إضافة بالاسم</Button>
        {nameTaken && newName.trim() !== '' && <p className="modal-note">هذا الاسم موجود بالفعل.</p>}
      </div>}
    </form>
    </div>
    <div className="worker-list-head no-print">
      <h3>أرصدة الشهر</h3>
      {salaries.data?.items && salaries.data.items.length > 0 && <span className="worker-list-total" data-testid="salary-remaining-total">متبقي المرتبات <b className="admin-mono">{m(salaries.data.totalRemaining)}</b></span>}
      <MonthField label="الشهر" ariaLabel="الشهر" value={month} digits={digits} onChange={setMonth} />
    </div>
    {error && <p role="alert" className="admin-login-error">{error}<ErrorDetails text={errorDetails} /></p>}
    <Status loading={list.loading} error={list.error} errorDetails={list.errorDetails} />
    {list.data && (list.data.length === 0 ? <Empty title="لا يوجد أشخاص" description="أضف الاسم من النموذج أعلاه." /> : list.data.map((w) => {
      // One person is paid one way: monthly (salary ÷ 30 × shifts) or daily (day rate × days present). The mode says which,
      // and the other way reads as not applicable instead of looking like data nobody entered.
      const daily = !w.shiftsFromCashier && w.dayRate != null
      const mode = daily ? 'يومية (اليومية × أيام الحضور)' : 'شهري (المرتب الشهري ÷ 30 × الشيفتات)'
      const formula = daily
        ? `${m(w.dayRate ?? 0)} × ${w.daysPresent ?? 0} = ${m(w.earned)}`
        : w.monthlySalary == null
          ? 'المرتب الشهري مش متحدد، فالمستحق صفر لحد ما تحدده'
          : `${m(w.monthlySalary)} ÷ 30 × ${w.shifts} = ${m(w.earned)}`
      return <div key={w.workerId} className="worker-card ui-card" data-testid="worker-card">
      <button type="button" className="worker-head" aria-expanded={open === w.workerId} aria-controls={`worker-${w.workerId}`} onClick={() => void toggle(w.workerId)}><ChevronDown className="worker-chevron" aria-hidden="true" size={18} /><span className="worker-head-name"><strong>{w.name}</strong>{w.isStaffAccount && <span className="worker-tag">موظف</span>}{w.hasOpenShift && <span className="worker-tag" data-testid="worker-open-shift">شيفت جاري</span>}</span><span className={`worker-balance ${w.balance < 0 ? 'is-negative' : ''}`} data-testid="worker-balance"><small>الرصيد بعد المسحوب</small><b>{w.balance < 0 ? 'عليه ' : 'له '}<span className="admin-mono">{m(Math.abs(w.balance))}</span></b></span></button>
      {open === w.workerId && <div id={`worker-${w.workerId}`} className="worker-body">
      <dl className="calm-detail-list worker-figures">
        <div><dt>طريقة الحساب</dt><dd data-testid="worker-pay-mode">{mode}</dd></div>
        {!daily && <div><dt>المرتب الشهري</dt><dd className="admin-mono">{w.monthlySalary === null ? 'غير محدد' : m(w.monthlySalary)}</dd></div>}
        {!daily && w.shiftsFromCashier && <div><dt>ساعات فتح الكاشير</dt><dd className="admin-mono" data-testid="worker-hours">{w.hoursOpen}</dd></div>}
        {!daily && <div><dt>{w.shiftsFromCashier ? 'الشيفتات (تقريبًا)' : 'الشيفتات (أيام أدخلتها)'}</dt><dd className="admin-mono" data-testid="worker-shifts">{w.shifts}</dd></div>}
        {daily && <div><dt>اليومية</dt><dd className="admin-mono" data-testid="worker-day-rate">{m(w.dayRate ?? 0)}</dd></div>}
        {daily && <div><dt>أيام الحضور</dt><dd className="admin-mono" data-testid="worker-days-present">{w.daysPresent}</dd></div>}
        <div><dt>المستحق</dt><dd><span className="admin-mono">{m(w.earned)}</span><small className="worker-formula" data-testid="worker-formula">{formula}</small></dd></div>
        <div><dt>المسحوب</dt><dd className="admin-mono">{m(w.withdrawn)}</dd></div>
        {salaryOf(w.linkedUserId) && (() => { const sal = salaryOf(w.linkedUserId)!; return <div data-testid="worker-salary-remaining"><dt>المتبقي من المرتب</dt><dd><span className="admin-mono">{m(sal.remaining)}</span><small className="worker-formula">المرتب {m(sal.monthlyAmount)} − المدفوع {m(sal.paid)} − السلف {m(sal.advances)} = {m(sal.remaining)}</small></dd></div> })()}
      </dl>
      <p className="worker-pay-note" data-testid="worker-other-mode">{daily ? 'شغال باليومية، المرتب الشهري مش بيتحسب.' : 'شغال بالمرتب الشهري، اليومية مش بتتحسب.'}</p>
      {w.hasOpenShift && <p className="subheading" data-testid="worker-open-shift-note">{openShiftNote(w.hasOpenShift, w.openShiftStartedAt, (iso) => formatClock(iso, timezone, digits))}</p>}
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
        <div className="worker-edit-group">
          <span className="worker-edit-label">المرتب الشهري</span>
          <input inputMode="decimal" dir="ltr" placeholder="مرتب شهري جديد" value={wage[w.workerId] ?? ''} onChange={(e) => setWage((d) => ({ ...d, [w.workerId]: e.target.value }))} aria-label={`المرتب الشهري لـ ${w.name}`} />
          <Button size="sm" variant="secondary" disabled={busy === w.workerId + 'w' || !(wage[w.workerId] ?? '').trim()} onClick={() => saveWage(w.workerId, w.name)}>حفظ المرتب</Button>
        </div>
        <div className="worker-edit-group">
          <span className="worker-edit-label">اليومية</span>
          <input inputMode="decimal" dir="ltr" placeholder="يومية جديدة" value={dayRate[w.workerId] ?? ''} onChange={(e) => setDayRate((d) => ({ ...d, [w.workerId]: e.target.value }))} aria-label={`اليومية لـ ${w.name}`} />
          <Button size="sm" variant="secondary" disabled={busy === w.workerId + 'r' || !(dayRate[w.workerId] ?? '').trim()} onClick={() => saveDayRate(w.workerId, w.name)}>حفظ اليومية</Button>
        </div>
        {!w.shiftsFromCashier && (w.dayRate == null
          ? <div className="worker-edit-group">
              <span className="worker-edit-label">أيام العمل</span>
              <input inputMode="numeric" dir="ltr" placeholder="أيام العمل في الشهر" value={days[w.workerId] ?? ''} onChange={(e) => setDays((d) => ({ ...d, [w.workerId]: e.target.value }))} aria-label={`أيام عمل ${w.name}`} />
              <Button size="sm" variant="secondary" disabled={busy === w.workerId + 'd' || !(days[w.workerId] ?? '').trim()} onClick={() => saveDays(w.workerId, w.name)}>حفظ الأيام</Button>
            </div>
          : null)}
        <div className="worker-edit-group">
          <span className="worker-edit-label">الاسم</span>
          <input placeholder="اسم جديد" value={names[w.workerId] ?? ''} onChange={(e) => setNames((d) => ({ ...d, [w.workerId]: e.target.value }))} maxLength={100} aria-label={`اسم جديد لـ ${w.name}`} />
          <Button size="sm" variant="secondary" disabled={busy === w.workerId + 'n' || !(names[w.workerId] ?? '').trim() || (names[w.workerId] ?? '').trim() === w.name} onClick={() => saveName(w.workerId)}>حفظ الاسم</Button>
        </div>
        {!w.isStaffAccount && <Button size="sm" variant="secondary" disabled={busy === w.workerId + 'x'} onClick={async () => { if (await confirm({ title: 'إخفاء', danger: true, confirmLabel: 'إخفاء', message: `إخفاء ${w.name} من القائمة؟ سجلته وفلوسه محفوظة، ولو ضفت نفس الاسم تاني بيرجع بتاريخه.` })) void run(w.workerId + 'x', `تم حذف ${w.name}`, async () => { await deactivateWorker(token, w.workerId); setOpen('') }) }}>حذف</Button>}
      </div>
      </div>}
    </div>}))}
  </div>
}
