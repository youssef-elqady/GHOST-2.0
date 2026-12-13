'use client'

import { useState } from 'react'
import Link from 'next/link'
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
import { recordExpense } from '@/lib/api-expenses'
import type { WorkerBalance } from '@/lib/api-v2'
import { fullSalaryHandover, salaryLeft, suggestedMonthly } from '@/lib/worker-pay'
import { createWorker, deactivateWorker, renameWorker, getWorkerBalances, listWorkerEntries, setWorkerDays, setWorkerWage, type WorkerEntry } from '@/lib/api-v2'
import { AdminAttendanceDay } from '@/components/admin-attendance-day'
import { listUsers, type ApiUser } from '@/lib/ghost-api'
import { getSalaries, getSalaryRecord, setSalary, type SalaryRecordRow } from '@/lib/api-expenses'
import { foldName } from '@/lib/customer-search'
import { useEffect } from 'react'
import { ChevronDown } from 'lucide-react'
import { parseMoney } from '@/lib/money'
import { rawErrorDetails } from '@/lib/error-details'
import styles from '@/components/admin-workers.module.css'

type Props = { token: string; digits: DigitMode; timezone: string }

/** Workers who take cash from the drawer. The daily wage and the balance exist only on this admin page. balance = wage x days worked - withdrawn, for the chosen month. */
export function AdminWorkers({ token, digits, timezone }: Props) {
  const [month, setMonth] = useState(() => todayYmd(timezone).slice(0, 7))
  const [tick, setTick] = useState(0)
  const [wage, setWage] = useState<Record<string, string>>({})
  const [names, setNames] = useState<Record<string, string>>({})
  const [days, setDays] = useState<Record<string, string>>({})
  const [paid, setPaid] = useState<Record<string, string>>({})
  const [approved, setApproved] = useState<Record<string, string>>({})
  const [calcRate, setCalcRate] = useState<Record<string, string>>({})
  const [record, setRecord] = useState<{ workerId: string; rows: SalaryRecordRow[] } | null>(null)
  const [advance, setAdvance] = useState<Record<string, string>>({})
  const [advanceNote, setAdvanceNote] = useState<Record<string, string>>({})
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

  // Owner, 7 Dec 2026: a day rate with no end stood for every day after it, so a salary set afterwards was never paid.
  // Ending it keeps every day already earned and lets the monthly salary take over from the next month.
  // Paying the full month even though fewer days were worked: the difference stays against him and comes off next month,
  // which is the recorded rule. The dialog states that before anything is recorded.
  async function payFullSalary(w: WorkerBalance) {
    const sal = salaryOf(w.linkedUserId)
    if (!sal) return
    // The advances were already handed over, so what completes the full salary is what is left after them. This is the
    // same function the note prints from, so the sentence and the recorded amount cannot disagree.
    const { handover, after } = fullSalaryHandover({ monthlyAmount: sal.monthlyAmount, paid: sal.paid, advances: sal.advances })
    if (handover <= 0) return
    if (!(await confirm({
      title: 'صرف المرتب الكامل',
      confirmLabel: 'صرف',
      message: `يخرج من الخزينة ${m(handover)} لـ ${w.name}. يتسجل عليه بعد الصرف ${m(after)}.`,
    }))) return
    await run(w.workerId + 'p', `تم صرف ${m(handover)} لـ ${w.name}`, async () => {
      await recordExpense(token, { category: 'مرتبات', amount: handover, paidAt: new Date().toISOString(), source: 'Treasury', staffUserId: w.linkedUserId, note: `مرتب ${month}` })
    })
  }

  // Owner, 12 Dec 2026: the advance is recorded from this page. It is the same expense the salaries ledger already counts
  // (category سلف tied to the staff member), so متبقي المرتب drops here with no second rule and no new endpoint.
  async function payAdvance(w: WorkerBalance) {
    const v = parseMoney(advance[w.workerId] ?? '')
    if (!Number.isFinite(v) || v <= 0) { setError('اكتب مبلغ سلفة صحيح أكبر من صفر.'); return }
    const note = (advanceNote[w.workerId] ?? '').trim()
    if (!(await confirm({
      title: 'تسجيل سلفة',
      confirmLabel: 'تسجيل',
      message: `تخرج ${m(v)} من الخزينة سلفة لـ ${w.name}، وتتخصم من متبقي مرتب ${month}.`,
    }))) return
    await run(w.workerId + 'a', `اتسجلت سلفة ${m(v)} لـ ${w.name}`, async () => {
      await recordExpense(token, { category: 'سلف', amount: v, paidAt: new Date().toISOString(), source: 'Treasury', staffUserId: w.linkedUserId, note: note || `سلفة ${month}` })
      setAdvance((d) => { const n = { ...d }; delete n[w.workerId]; return n })
      setAdvanceNote((d) => { const n = { ...d }; delete n[w.workerId]; return n })
    })
  }

  // Owner, 12 Dec 2026: the admin sets the paid amount himself, and paying past what is left of the approved amount is
  // allowed after he confirms a warning. The payment stays an ordinary salary expense: no advance and no debt is made
  // from the difference. The salary month is sent as its own field, so the real paid date stays the real date.
  async function paySalary(w: WorkerBalance) {
    const v = parseMoney(paid[w.workerId] ?? '')
    if (!Number.isFinite(v) || v <= 0) { setError('اكتب مبلغ صرف صحيح أكبر من صفر.'); return }
    const sal = salaryOf(w.linkedUserId)
    const left = sal ? sal.remaining : null
    const overBy = left === null ? 0 : Math.round((v - left) * 100) / 100
    const warning = `المرتب المعتمد لشهر ${month} هو ${sal ? m(sal.monthlyAmount) : '—'} ج.م، والمتبقي منه ${left === null ? '—' : m(left)} ج.م. المبلغ اللي كتبته ${m(v)} ج.م، يعني زيادة ${m(overBy)} ج.م. لو أكدت، هيتسجل صرف عادي من الخزينة باسم ${w.name}، ومش هيتحول سلفة ولا دين عليه.`
    if (left !== null && v > left) {
      if (!(await confirm({ title: 'المبلغ أكبر من المرتب المعتمد', confirmLabel: 'أكد الصرف', message: warning }))) return
    } else if (!(await confirm({ title: 'تسجيل صرف', confirmLabel: 'صرف', message: `يخرج من الخزينة ${m(v)} لـ ${w.name}، ويتحسب على مرتب ${month}.` }))) return

    const record = (acknowledged: boolean) => recordExpense(token, {
      category: 'مرتبات', amount: v, paidAt: new Date().toISOString(), source: 'Treasury',
      staffUserId: w.linkedUserId, note: `مرتب ${month}`, salaryMonth: month,
      overApprovedAcknowledged: acknowledged,
    })

    await run(w.workerId + 's', `تم صرف ${m(v)} لـ ${w.name}`, async () => {
      try {
        await record(left !== null && v > left)
      } catch (e) {
        // The row on screen may be behind another payment: the server refuses with a code and the truth, and the admin
        // confirms the warning here before the same amount is sent again with his confirmation.
        if ((e as { code?: string }).code !== 'SalaryOverApproved') throw e
        if (!(await confirm({ title: 'المبلغ أكبر من المرتب المعتمد', confirmLabel: 'أكد الصرف', message: warning }))) return
        await record(true)
      }
      setPaid((d) => { const n = { ...d }; delete n[w.workerId]; return n })
    })
  }

  function saveApproved(w: WorkerBalance) {
    const v = parseMoney(approved[w.workerId] ?? '')
    if (!Number.isFinite(v) || v < 0) { setError('اكتب مبلغًا معتمدًا صحيحًا.'); return }
    if (!w.linkedUserId) return
    void run(w.workerId + 'ap', `المعتمد لشهر ${month} بقى ${m(v)}`, async () => {
      await setSalary(token, w.linkedUserId!, v, todayYmd(timezone), month)
      setApproved((d) => { const n = { ...d }; delete n[w.workerId]; return n })
    })
  }

  // سجل المرتبات: الشهور السابقة سطر لكل شهر (الشهر، الأيام، المعتمد، اتدفع، الباقي)، والكارت يفضل على الشهر الحالي.
  async function openRecord(w: WorkerBalance) {
    if (!w.linkedUserId) return
    if (record?.workerId === w.workerId) { setRecord(null); return }
    try {
      const rows = await getSalaryRecord(token, w.linkedUserId, month, 12)
      setRecord({ workerId: w.workerId, rows })
    } catch (e) {
      setError(e instanceof Error ? e.message : 'تعذر تحميل سجل المرتبات.')
    }
  }

  function saveDays(id: string, name: string) {
    const raw = (days[id] ?? '').trim()
    const v = Number(raw)
    if (raw === '' || !Number.isInteger(v) || v < 0 || v > 31) { setError('أيام العمل رقم صحيح من 0 إلى 31.'); return }
    void run(id + 'd', `تم حفظ ${v} يوم عمل لـ ${name}`, async () => { await setWorkerDays(token, id, { month, daysWorked: v }); setDays((d) => { const n = { ...d }; delete n[id]; return n }) })
  }

  return <div className={`admin-page-content ${styles.screen}`}>
    <PageHeader title="العاملون" description="ساعات كل شخص في الشهر المختار ومرتبه، وما سحبه، والباقي له أو عليه." />
    <p className="subheading" data-testid="worker-attendance-source">ساعات العمل بتتسجل من الشيفتات، والمرتب بيتحسب عليها. اللي على يومية بتتسجل أيامه وتتصحح من كارت «حضور يوم» اللي تحت.</p>
    <div className="workers-top">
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
    <div className={`worker-list-head no-print ${styles.listHead}`}>
      <h3>أرصدة الشهر</h3>
      {salaries.data?.items && salaries.data.items.length > 0 && <span className="worker-list-total" data-testid="salary-remaining-total">المرتبات الشهرية <b className="admin-mono">{m(salaries.data.totalMonthly)}</b> · المستحق عن العمل (بيان) <b className="admin-mono" data-testid="salary-due-total">{m(salaries.data.totalDue)}</b> · الباقي من المراتب المعتمدة <b className="admin-mono">{m(salaries.data.totalRemaining)}</b></span>}
      <div className={styles.listHeadEnd}><MonthField label="الشهر" ariaLabel="الشهر" value={month} digits={digits} onChange={setMonth} /></div>
    </div>
    {error && <p role="alert" className="admin-login-error">{error}<ErrorDetails text={errorDetails} /></p>}
    <Status loading={list.loading} error={list.error} errorDetails={list.errorDetails} />
    {list.data && (list.data.length === 0 ? <Empty title="لا يوجد أشخاص" description="أضف الاسم من النموذج أعلاه." /> : list.data.map((w) => {
      // One payroll path (owner, 12 Dec 2026): a monthly salary the admin sets. The card shows the work as a record, the
      // due as a control figure, and the money on the approved amount. A day rate is only a calculator further down.
      const hoursFigure = w.shiftsFromCashier ? w.hoursOpen : null
      const daysWorked = w.shiftsFromCashier ? w.shifts : (w.daysPresent ?? 0)
      const fullSalary = w.monthlySalary
      const gap = fullSalary == null ? null : Math.round((w.earned - fullSalary) * 100) / 100
      const salaryRow = w.linkedUserId ? salaryOf(w.linkedUserId) : null
      const leftOfSalary = salaryRow ? salaryLeft({ monthlyAmount: salaryRow.monthlyAmount, paid: salaryRow.paid, advances: salaryRow.advances }) : null
      return <div key={w.workerId} className={`worker-card ui-card ${styles.card}`} data-testid="worker-card">
      <button type="button" className={`worker-head ${styles.head}`} aria-expanded={open === w.workerId} aria-controls={`worker-${w.workerId}`} onClick={() => void toggle(w.workerId)}><ChevronDown className="worker-chevron" aria-hidden="true" size={18} /><span className="worker-head-name"><strong>{w.name}</strong>{w.isStaffAccount && <span className="worker-tag">موظف</span>}{w.hasOpenShift && <span className="worker-tag" data-testid="worker-open-shift">شيفت جاري</span>}</span><span className={`worker-balance ${styles.balance} ${w.balance < 0 ? 'is-negative' : ''}`} data-testid="worker-balance"><small>الرصيد بعد المسحوب</small><b>{w.balance < 0 ? 'عليه ' : 'له '}<span className="admin-mono">{m(Math.abs(w.balance))}</span></b></span></button>
      {open === w.workerId && <div id={`worker-${w.workerId}`} className="worker-body">
      <dl className={`calm-detail-list worker-figures ${styles.figures}`} data-testid="worker-figures">
        <div><dt>{hoursFigure === null ? 'أيام العمل' : 'ساعات العمل'}</dt><dd className="admin-mono" data-testid="worker-days">{hoursFigure === null ? daysWorked : hoursFigure}{hoursFigure !== null && w.shifts > 0 ? <small className="worker-hours">{w.shifts} شيفت</small> : null}</dd></div>
        <div><dt>المستحق (بيان)</dt><dd className="admin-mono" data-testid="worker-earned">{m(w.earned)}</dd></div>
        {salaryRow && <div><dt>المعتمد</dt><dd className="admin-mono" data-testid="worker-approved">{m(salaryRow.monthlyAmount)}</dd></div>}
        {salaryRow && <div><dt>اتدفع</dt><dd className="admin-mono" data-testid="worker-paid">{m(salaryRow.paid)}</dd></div>}
        {salaryRow && salaryRow.overPaid > 0 && <div><dt>زيادة مدفوعة</dt><dd className="admin-mono" data-testid="worker-over-paid">{m(salaryRow.overPaid)}</dd></div>}
        {leftOfSalary !== null && <div><dt>الباقي من المرتب</dt><dd className={`admin-mono${leftOfSalary < 0 ? ' is-negative' : ''}`} data-testid="worker-salary-left">{leftOfSalary < 0 ? <>عليه <span className="admin-mono">{m(Math.abs(leftOfSalary))}</span> (سلفة)</> : <>له <span className="admin-mono">{m(leftOfSalary)}</span></>}</dd></div>}
        <div><dt>المرتب الشهري</dt><dd className="admin-mono" data-testid="worker-full-salary">{fullSalary === null ? '—' : m(fullSalary)}</dd></div>
        {/* No sign characters: in RTL a minus reads as a typo, so the label carries the direction and the amount stays positive. */}
        <div><dt>الفرق عن المرتب الكامل</dt><dd className="admin-mono" data-testid="worker-gap">{gap === null ? '—' : m(Math.abs(gap))}</dd></div>
      </dl>
      {/* The attendance page stays its own screen (owner, 12 Dec 2026) and this is the way in from the person's card. It
          opens already filtered on him where he has a staff account, which is the only case the page can filter by. */}
      <p className="worker-pay-note" data-testid="worker-attendance-link">
        <Link href={w.linkedUserId ? `/admin/attendance?staff=${encodeURIComponent(w.linkedUserId)}` : '/admin/attendance'}>الحضور وساعات العمل</Link>
        {w.linkedUserId && <Button size="sm" variant="secondary" data-testid="worker-salary-record-open" onClick={() => void openRecord(w)}>سجل المرتبات</Button>}
      </p>
      {w.linkedUserId && record?.workerId === w.workerId && <div className="record-table-wrap" data-testid="worker-salary-record">
        <table className={`record-table ${styles.entries}`} aria-label="سجل المرتبات">
          <thead><tr><th scope="col">الشهر</th><th scope="col">الأيام</th><th scope="col">المعتمد</th><th scope="col">اتدفع</th><th scope="col">الباقي</th></tr></thead>
          <tbody>{record.rows.map((r) => <tr key={r.month} data-testid={`salary-record-${r.month}`}>
            <td>{r.month}</td>
            <td className="admin-mono">{r.days}</td>
            <td className="admin-mono">{m(r.approved)}</td>
            <td className="admin-mono">{m(r.paid)}</td>
            <td className={`admin-mono${r.remaining < 0 ? ' is-negative' : ''}`}>{m(r.remaining)}</td>
          </tr>)}</tbody>
        </table>
      </div>}
      <p className="worker-pay-note" data-testid="worker-withdrawn-note">المسحوب هذا الشهر <b className="admin-mono">{m(w.withdrawn)}</b></p>
      {salaryRow && salaryRow.paid > 0 && <p className="worker-pay-note" data-testid="worker-paid-note">اتدفع من المرتب <b className="admin-mono">{m(salaryRow.paid)}</b></p>}
      {fullSalary !== null && w.linkedUserId && salaryOf(w.linkedUserId) && (() => {
        // Two figures and nothing else: what leaves the treasury, and what the salary ledger records against him after it.
        const pay = fullSalaryHandover({ monthlyAmount: salaryOf(w.linkedUserId)!.monthlyAmount, paid: salaryOf(w.linkedUserId)!.paid, advances: salaryOf(w.linkedUserId)!.advances })
        if (pay.handover <= 0) return null
        return <div className="worker-pay-full">
          <Button size="sm" variant="secondary" disabled={busy === w.workerId + 'p'} onClick={() => void payFullSalary(w)}>صرف المرتب الكامل</Button>
          <p className="worker-pay-note" data-testid="pay-full-consequence">يخرج من الخزينة <b className="admin-mono">{m(pay.handover)}</b>. يتسجل عليه بعد الصرف <b className="admin-mono">{m(pay.after)}</b>.</p>
          {gap !== null && gap < 0 && <p className="worker-pay-note" data-testid="pay-full-basis">الفرق {m(Math.abs(gap))} فوق هو فرق أيام العمل عن المرتب الكامل، مش دين على العامل في دفتر المرتبات.</p>}
        </div>
      })()}
      {w.linkedUserId && <div className={styles.advance} data-testid="worker-pay">
        <span className={styles.advanceLabel}>صرف</span>
        <input className={styles.advanceAmount} inputMode="decimal" dir="ltr" placeholder="المبلغ المدفوع" value={paid[w.workerId] ?? ''} onChange={(e) => setPaid((d) => ({ ...d, [w.workerId]: e.target.value }))} aria-label={`المبلغ المدفوع لـ ${w.name}`} />
        <Button size="sm" variant="secondary" disabled={busy === w.workerId + 's' || !(paid[w.workerId] ?? '').trim()} onClick={() => void paySalary(w)}>تسجيل صرف</Button>
      </div>}
      {w.linkedUserId && <div className={styles.advance} data-testid="worker-advance">
        <span className={styles.advanceLabel}>سلفة</span>
        <input className={styles.advanceAmount} inputMode="decimal" dir="ltr" placeholder="مبلغ السلفة" value={advance[w.workerId] ?? ''} onChange={(e) => setAdvance((d) => ({ ...d, [w.workerId]: e.target.value }))} aria-label={`مبلغ سلفة ${w.name}`} />
        <input className={styles.advanceNote} placeholder="سبب السلفة (اختياري)" maxLength={200} value={advanceNote[w.workerId] ?? ''} onChange={(e) => setAdvanceNote((d) => ({ ...d, [w.workerId]: e.target.value }))} aria-label={`سبب سلفة ${w.name}`} />
        <Button size="sm" variant="secondary" disabled={busy === w.workerId + 'a' || !(advance[w.workerId] ?? '').trim()} onClick={() => void payAdvance(w)}>تسجيل سلفة</Button>
      </div>}
      {w.hasOpenShift && <p className="subheading" data-testid="worker-open-shift-note">{openShiftNote(w.hasOpenShift, w.openShiftStartedAt, (iso) => formatClock(iso, timezone, digits))}</p>}
      {open === w.workerId && (entries === null ? <p className="subheading">جارٍ التحميل…</p> : entries.length === 0 ? <p className="subheading">لا توجد سحوبات في هذا الشهر.</p> : <div className="record-table-wrap"><table className={`record-table ${styles.entries}`} aria-label="سحوبات الشهر">
        <thead><tr><th scope="col">المبلغ</th><th scope="col">الوقت</th><th scope="col">الكاشير</th><th scope="col">ملاحظة</th><th scope="col">السبب</th></tr></thead>
        <tbody>{entries.map((x) => <tr key={x.id}>
          <td className="admin-mono">{x.isReversal ? '−' : ''}{m(Math.abs(x.amount))}{x.isReversal ? ' (إلغاء سحب)' : x.isReversed ? ' (ملغي)' : ''}</td>
          <td className="num">{formatDayTime(x.createdAt, timezone, digits)}</td>
          <td>{x.cashierName || '—'}</td>
          <td className="rec-note">{x.note || '—'}</td>
          <td className="rec-note">{x.reason || '—'}</td>
        </tr>)}</tbody>
      </table></div>)}
      <div className={`worker-edit ${styles.edit}`}>
        <div className={`worker-edit-group ${styles.editGroup}`} data-testid="worker-wage-editor">
          <span className="worker-edit-label">المرتب الشهري</span>
          <input inputMode="decimal" dir="ltr" placeholder="مرتب شهري جديد" value={wage[w.workerId] ?? ''} onChange={(e) => setWage((d) => ({ ...d, [w.workerId]: e.target.value }))} aria-label={`المرتب الشهري لـ ${w.name}`} />
          <Button size="sm" variant="secondary" disabled={busy === w.workerId + 'w' || !(wage[w.workerId] ?? '').trim()} onClick={() => saveWage(w.workerId, w.name)}>حفظ المرتب</Button>
        </div>
        <div className={`worker-edit-group ${styles.editGroup}`} data-testid="worker-calculator">
          <span className="worker-edit-label">حاسبة اليومية</span>
          <input inputMode="decimal" dir="ltr" placeholder="اليومية" value={calcRate[w.workerId] ?? (w.dayRate != null ? String(w.dayRate) : '')} onChange={(e) => setCalcRate((d) => ({ ...d, [w.workerId]: e.target.value }))} aria-label={`اليومية لـ ${w.name}`} />
          <span className="worker-pay-note" data-testid="worker-calculator-suggestion">
            الشهر = {m(parseMoney(calcRate[w.workerId] ?? (w.dayRate != null ? String(w.dayRate) : '0')) || 0)} × 30 = <b className="admin-mono">{m(suggestedMonthly(parseMoney(calcRate[w.workerId] ?? (w.dayRate != null ? String(w.dayRate) : '0')) || 0))}</b>
          </span>
          {/* The number lands where this person's approved amount is entered: the month row on his staff account when he has
            one, and the monthly salary on his card when he does not - which is the figure the salaries page already reads
            for a helper (owner, 12 Dec 2026). */}
          <Button size="sm" variant="secondary" onClick={() => { const v = parseMoney(calcRate[w.workerId] ?? (w.dayRate != null ? String(w.dayRate) : '')); if (!Number.isFinite(v) || v <= 0) { setError('اكتب يومية صحيحة أكبر من صفر.'); return } const suggested = String(suggestedMonthly(v)); if (w.linkedUserId) setApproved((d) => ({ ...d, [w.workerId]: suggested })); else setWage((d) => ({ ...d, [w.workerId]: suggested })) }}>استخدم الرقم</Button>
        </div>
        {w.linkedUserId && <div className={`worker-edit-group ${styles.editGroup}`} data-testid="worker-approved-editor">
          <span className="worker-edit-label">المبلغ المعتمد لشهر {month}</span>
          <input inputMode="decimal" dir="ltr" placeholder="المبلغ المعتمد" value={approved[w.workerId] ?? ''} onChange={(e) => setApproved((d) => ({ ...d, [w.workerId]: e.target.value }))} aria-label={`المبلغ المعتمد لـ ${w.name}`} />
          <Button size="sm" variant="secondary" disabled={busy === w.workerId + 'ap' || !(approved[w.workerId] ?? '').trim()} onClick={() => saveApproved(w)}>حفظ المعتمد</Button>
        </div>}
        {!w.shiftsFromCashier && (w.dayRate == null
          ? <div className="worker-edit-group">
              <span className="worker-edit-label">أيام العمل</span>
              <input inputMode="numeric" dir="ltr" placeholder="أيام العمل في الشهر" value={days[w.workerId] ?? ''} onChange={(e) => setDays((d) => ({ ...d, [w.workerId]: e.target.value }))} aria-label={`أيام عمل ${w.name}`} />
              <Button size="sm" variant="secondary" disabled={busy === w.workerId + 'd' || !(days[w.workerId] ?? '').trim()} onClick={() => saveDays(w.workerId, w.name)}>حفظ الأيام</Button>
            </div>
          : null)}
        <div className={`worker-edit-group ${styles.editGroup}`}>
          <span className="worker-edit-label">الاسم</span>
          <input placeholder="اسم جديد" value={names[w.workerId] ?? ''} onChange={(e) => setNames((d) => ({ ...d, [w.workerId]: e.target.value }))} maxLength={100} aria-label={`اسم جديد لـ ${w.name}`} />
          <Button size="sm" variant="secondary" disabled={busy === w.workerId + 'n' || !(names[w.workerId] ?? '').trim() || (names[w.workerId] ?? '').trim() === w.name} onClick={() => saveName(w.workerId)}>حفظ الاسم</Button>
        </div>
        {!w.isStaffAccount && <div className={styles.dangerZone}><Button size="sm" variant="danger" disabled={busy === w.workerId + 'x'} onClick={async () => { if (await confirm({ title: 'إخفاء', danger: true, confirmLabel: 'إخفاء', message: `إخفاء ${w.name} من القائمة؟ سجلته وفلوسه محفوظة، ولو ضفت نفس الاسم تاني بيرجع بتاريخه.` })) void run(w.workerId + 'x', `تم حذف ${w.name}`, async () => { await deactivateWorker(token, w.workerId); setOpen('') }) }}>حذف</Button></div>}
      </div>
      </div>}
    </div>}))}
  </div>
}
