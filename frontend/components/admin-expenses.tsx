'use client'

import { useMemo, useState } from 'react'
import { dayEndInstant, dayStartInstant, recordedDayInstant } from '@/lib/venue-day'
import { Plus } from 'lucide-react'
import { Alert } from '@/components/ui/alert'
import { PageHeader } from '@/components/ui/page-header'
import { DateField } from '@/components/date-field'
import { PeriodControl } from '@/components/period-control'
import { rangeFor, type PeriodPreset } from '@/lib/period'
import { formatDay } from '@/lib/dates'
import { useLoad } from '@/components/admin-common'
import { useToast } from '@/components/toast'
import { ErrorDetails } from '@/components/error-details'
import { rawErrorDetails } from '@/lib/error-details'
import { formatCurrency, formatDigits, todayYmd, type DigitMode } from '@/lib/admin-format'
import { salaryMonthFor } from '@/lib/worker-pay'
import {
  getExpenseCategories,
  getExpenses,
  getConsumptions,
  recordConsumption,
  reverseConsumption,
  recordExpense,
  reverseExpense,
  type ExpensePage,
  type MoneySource,
  type ConsumptionPage,
} from '@/lib/api-expenses'
import { listAllProducts, listUsers } from '@/lib/ghost-api'
import { EXPENSE_SOURCES, NO_EXPENSE_SOURCE, expenseSourceLabel, expenseSourceProblem, type ExpenseSourceChoice } from '@/lib/expense-sources'
import { Card } from '@/components/ui/card'
import { Grid } from '@/components/ui/grid'
import { Button } from '@/components/ui/button'
import styles from '@/components/admin-expenses.module.css'

type Props = { token: string; digits: DigitMode; timezone: string }

const pad = (n: number) => String(n).padStart(2, '0')
// Dates are venue days (Africa/Cairo), never the browser's: a window built from the browser clock hides money
// recorded after the venue's midnight (suite 47575473817, 6 Dec 2026).
const localDay = (d: Date, timezone: string) => todayYmd(timezone, d)
const dayStart = dayStartInstant
const dayEnd = dayEndInstant

function Stat({ label, value, hint, tone }: { label: string; value: string; hint?: string; tone?: 'good' | 'bad' }) {
  return <Card density="compact" className={`admin-stat-card ${styles.stat}`}>
    <p>{label}</p>
    <strong className={`admin-mono${tone ? ` ${tone === 'good' ? styles.statGood : styles.statBad}` : ''}`}>{value}</strong>
    {hint && <p className={styles.statHint}>{hint}</p>}
  </Card>
}

/**
 * Expenses only: every pound that leaves the shop under a named heading (rent, utilities, maintenance, supplies or a
 * heading the admin types), paid from the drawer, from the treasury or from outside it, plus what staff took from stock.
 * Salaries live on العاملون والمسحوبات (owner, 5 Dec 2026: one subject per page, and that page already holds the salary,
 * the attendance and the المستحق formula), so this page never shows a salary figure of its own.
 */
export function AdminExpenses({ token, digits, timezone }: Props) {
  // Owner, 13 Dec 2026: the same period control as the other money screens, opening on today.
  const [preset, setPreset] = useState<PeriodPreset>('today')
  const [from, setFrom] = useState(() => todayYmd(timezone))
  const [to, setTo] = useState(() => todayYmd(timezone))
  const pickPreset = (next: PeriodPreset) => {
    setPreset(next)
    if (next === 'custom') return
    const range = rangeFor(next, todayYmd(timezone))
    setFrom(range.from)
    setTo(range.to)
  }
  const valid = !!from && !!to && to >= from

  const [form, setForm] = useState({ category: 'إيجار', amount: '', paidAt: todayYmd(timezone), source: NO_EXPENSE_SOURCE as ExpenseSourceChoice, staffUserId: '', note: '', coveredMonths: '1' })
  const [takeForm, setTakeForm] = useState({ staffUserId: '', productId: '', quantity: '1' })
  const [busy, setBusy] = useState(false)
  const [message, setMessage] = useState<{ tone: 'good' | 'bad'; text: string; details?: string } | null>(null)
  const toast = useToast()
  const [reversing, setReversing] = useState<{ id: string; reason: string } | null>(null)
  const [reload, setReload] = useState(0)

  const state = useLoad<{ page: ExpensePage; categories: string[]; staff: { id: string; name: string }[]; taken: ConsumptionPage; products: { id: string; name: string }[] } | null>(async () => {
    if (!valid) return null
    const [page, categories, users, taken, products] = await Promise.all([
      getExpenses(token, dayStart(from), dayEnd(to)),
      getExpenseCategories(token),
      listUsers(token, { role: 'Staff', pageSize: 100 }),
      getConsumptions(token, dayStart(from), dayEnd(to)),
      listAllProducts(token, undefined, false, true),
    ])
    return {
      page,
      categories,
      staff: (users.items ?? []).map((u) => ({ id: u.id, name: u.fullName || u.userName })),
      taken,
      products: (products ?? []).map((p) => ({ id: p.id, name: p.name })),
    }
  }, [token, from, to, reload])

  const d = state.data
  const m = (v: number) => formatCurrency(v, digits)
  const n = (v: number) => formatDigits(new Intl.NumberFormat('en-US', { maximumFractionDigits: 2 }).format(v), digits)
  const staffOptions = useMemo(() => d?.staff ?? [], [d])

  async function run(action: () => Promise<unknown>, ok: string) {
    setBusy(true); setMessage(null)
    try {
      await action()
      toast.success(ok)
      setReload((x) => x + 1)
      return true
    } catch (error) {
      setMessage({ tone: 'bad', text: error instanceof Error ? error.message : 'تعذر تنفيذ العملية.', details: rawErrorDetails(error) })
      return false
    } finally {
      setBusy(false)
    }
  }

  async function submitExpense() {
    const amount = Number(form.amount)
    if (!form.category.trim()) { setMessage({ tone: 'bad', text: 'اختر بند المصروف.' }); return }
    // Owner, 16 Dec 2026: no preselected payment source. The form arrives with nothing chosen, so the save asks instead of
    // recording the expense as paid from the admin's own pocket - which booked a debt to him the venue never owed.
    const sourceProblem = expenseSourceProblem(form.source)
    if (sourceProblem) { setMessage({ tone: 'bad', text: sourceProblem }); return }
    const forStaff = form.category.trim() === 'مرتبات' || form.category.trim() === 'سلف'
    if (forStaff && !form.staffUserId) { setMessage({ tone: 'bad', text: 'اختر الموظف لهذا البند.' }); return }
    if (!Number.isFinite(amount) || amount <= 0) { setMessage({ tone: 'bad', text: 'اكتب مبلغاً أكبر من صفر.' }); return }
    const done = await run(() => recordExpense(token, {
      category: form.category.trim(),
      amount,
      paidAt: recordedDayInstant(form.paidAt, timezone),
      source: form.source as MoneySource,
      staffUserId: forStaff ? form.staffUserId || null : null,
      note: form.note.trim() || null,
      coveredMonths: Math.min(36, Math.max(1, Math.floor(Number(form.coveredMonths)) || 1)),
      // A salary always names the month it settles (owner, 16 Dec 2026): the venue month of the day it was paid. Without
      // it the row carried no month and was counted against the month it was paid in, so the month it belonged to stayed
      // payable. Every other heading, an advance included, stays on the month it was paid in.
      salaryMonth: salaryMonthFor(form.category.trim(), form.paidAt),
    }), 'تم تسجيل المصروف.')
    if (done) setForm({ ...form, amount: '', note: '' })
  }

  async function submitTake() {
    const quantity = Number(takeForm.quantity)
    if (!takeForm.staffUserId) { setMessage({ tone: 'bad', text: 'اختر الموظف.' }); return }
    if (!takeForm.productId) { setMessage({ tone: 'bad', text: 'اختر المنتج.' }); return }
    if (!Number.isFinite(quantity) || quantity <= 0) { setMessage({ tone: 'bad', text: 'اكتب كمية أكبر من صفر.' }); return }
    const done = await run(() => recordConsumption(token, { productId: takeForm.productId, quantity, staffUserId: takeForm.staffUserId }), 'تم تسجيل اللي أخده الموظف وخصمه من المخزون.')
    if (done) setTakeForm({ ...takeForm, quantity: '1' })
  }

  return (
    <div className={`admin-page-content ${styles.screen}`}>
      <PageHeader title="المصروفات" description="كل مبلغ يخرج من المكان تحت بند: إيجار، كهرباء ومياه، صيانة، مستلزمات أو بند تكتبه. المرتبات في صفحة العاملون والمسحوبات." />

      {message && <Alert variant={message.tone === 'good' ? 'success' : 'warning'}><div>{message.text}<ErrorDetails text={message.details} /></div></Alert>}
      {state.error && <Alert variant="warning">{state.error}</Alert>}

      <div className={`admin-table-tools ${styles.tools}`}>
        <PeriodControl preset={preset} from={from} to={to} timezone={timezone} digits={digits} onPreset={pickPreset} onFrom={setFrom} onTo={setTo} invalid={!valid} />
      </div>

      <Grid columns={3} gap={3} className={styles.stats} data-testid="expense-totals">
        <Stat label="إجمالي المصروفات" value={m(d?.page.total ?? 0)} hint="الشهر المختار" />
        <Stat label="مدفوع من درج الشيفت" value={m(d?.page.drawerTotal ?? 0)} hint="يظهر في إغلاق الشيفت" />
        <Stat label="دفعه الأدمن من ماله الشخصي" value={m(d?.page.outsideTotal ?? 0)} hint="يُسجل مستحقًا له، ومفيش نقد خارج من الدرج" />
        <Stat label="مدفوع من الخزنة (قبل القاعدة)" value={m(d?.page.treasuryTotal ?? 0)} hint="مصروفات قديمة مسجلة قبل 16 ديسمبر" />
      </Grid>

      <Card className={`admin-table-card ${styles.formCard}`}>
        <h3>إضافة مصروف</h3>
        <div className={`app-form ${styles.expenseForm}`}>
          <label>البند
            <select value={form.category} onChange={(e) => setForm({ ...form, category: e.target.value })}>
              {(d?.categories ?? ['مرتبات', 'إيجار', 'كهرباء ومياه', 'صيانة وتصليح', 'مستلزمات', 'سلف', 'أخرى']).map((c) => <option key={c} value={c}>{c}</option>)}
            </select>
          </label>
          <label>المبلغ (ج.م)
            <input inputMode="decimal" value={form.amount} onChange={(e) => setForm({ ...form, amount: e.target.value })} placeholder="0" />
          </label>
          <label>التاريخ
            <DateField value={form.paidAt} timezone={timezone} digits={digits} onChange={(v) => setForm({ ...form, paidAt: v })} />
          </label>
          <label>مصدر الدفع
            <select value={form.source} onChange={(e) => setForm({ ...form, source: e.target.value as ExpenseSourceChoice })}>
              <option value="">اختر مصدر الدفع</option>
              {EXPENSE_SOURCES.map((o) => <option key={o.value} value={o.value}>{o.label}</option>)}
            </select>
            <small>{EXPENSE_SOURCES.find((o) => o.value === form.source)?.hint ?? 'المصدر بيتحدد قبل الحفظ، ومفيش مصدر مختار من الأول.'}</small>
          </label>
          <label>يغطي كام شهر؟ (للفواتير زي الكهرباء)
            <input inputMode="numeric" value={form.coveredMonths} onChange={(e) => setForm({ ...form, coveredMonths: e.target.value })} placeholder="1" />
          </label>
          <label>الموظف (للمرتبات والسلف)
            <select value={form.staffUserId} onChange={(e) => setForm({ ...form, staffUserId: e.target.value })}>
              <option value="">بدون</option>
              {staffOptions.map((s) => <option key={s.id} value={s.id}>{s.name}</option>)}
            </select>
          </label>
          <label className="app-form-span2">ملاحظة
            <input value={form.note} onChange={(e) => setForm({ ...form, note: e.target.value })} placeholder="اختياري" />
          </label>
          <div className="app-form-actions">
          <button type="button" className="admin-primary-button" onClick={submitExpense} disabled={busy}>
            <Plus size={14} aria-hidden="true" /> تسجيل المصروف
          </button>
          </div>
        </div>
      </Card>

      <h3 className={styles.sectionTitle}>المصروفات في الفترة</h3>
      {state.loading && <p>جارٍ التحميل…</p>}
      {!state.loading && (d?.page.items.length ?? 0) === 0 ? <p>لا توجد مصروفات مسجلة في هذه الفترة.</p> : (
        <div className="admin-table-scroll">
          <table className={`admin-data-table ${styles.table}`} data-testid="expense-rows">
            <thead><tr><th scope="col">التاريخ</th><th scope="col">البند</th><th scope="col">المبلغ</th><th scope="col">المصدر</th><th scope="col">الموظف</th><th scope="col">ملاحظة</th><th scope="col" /></tr></thead>
            <tbody>
              {d?.page.items.map((row) => <tr key={row.id}>
                <td>{formatDay(row.paidAt, timezone, digits)}</td>
                <td><strong>{row.category}</strong></td>
                <td className={`admin-mono${row.amount < 0 ? ` ${styles.negative}` : ''}`}>{m(row.amount)}</td>
                <td>{expenseSourceLabel(row.source)}</td>
                <td>{row.staffName ?? '—'}</td>
                <td>{row.note ?? '—'}</td>
                <td>{row.isReversal ? 'عكس' : (
                  reversing?.id === row.id
                    ? <span className={styles.reverse}>
                        <input className={styles.reasonInput} value={reversing.reason} onChange={(e) => setReversing({ id: row.id, reason: e.target.value })} placeholder="سبب العكس" />
                        <Button variant="secondary" size="sm" onClick={async () => { const done = await run(() => reverseExpense(token, row.id, reversing.reason), 'تم عكس المصروف.'); if (done) setReversing(null) }}>تأكيد</Button>
                      </span>
                    : <Button variant="secondary" size="sm" onClick={() => setReversing({ id: row.id, reason: '' })}>عكس</Button>
                )}</td>
              </tr>)}
            </tbody>
          </table>
        </div>
      )}

      <h3 className={styles.sectionTitle}>المصروفات حسب البند</h3>
      {(d?.page.byCategory.length ?? 0) === 0 ? <p>لا توجد بيانات.</p> : (
        <div className="admin-table-scroll">
          <table className={`admin-data-table ${styles.table}`} data-testid="expense-categories">
            <thead><tr><th scope="col">البند</th><th scope="col">العدد</th><th scope="col">الإجمالي</th></tr></thead>
            <tbody>{d?.page.byCategory.map((c) => <tr key={c.category}><td>{c.category}</td><td className="admin-mono">{n(c.count)}</td><td className="admin-mono">{m(c.amount)}</td></tr>)}</tbody>
          </table>
        </div>
      )}

      <h3 className={styles.sectionTitle}>اللي أخده الموظفون</h3>
      <div className="admin-table-tools">
        <label className="admin-filter">الموظف
          <select data-testid="consumption-staff" value={takeForm.staffUserId} onChange={(e) => setTakeForm({ ...takeForm, staffUserId: e.target.value })}>
            <option value="">اختر الموظف</option>
            {staffOptions.map((s) => <option key={s.id} value={s.id}>{s.name}</option>)}
          </select>
        </label>
        <label className="admin-filter">المنتج
          <select data-testid="consumption-product" value={takeForm.productId} onChange={(e) => setTakeForm({ ...takeForm, productId: e.target.value })}>
            <option value="">اختر المنتج</option>
            {(d?.products ?? []).map((p) => <option key={p.id} value={p.id}>{p.name}</option>)}
          </select>
        </label>
        <label className="admin-filter">الكمية
          <input className={styles.qtyInput} data-testid="consumption-qty" inputMode="decimal" value={takeForm.quantity} onChange={(e) => setTakeForm({ ...takeForm, quantity: e.target.value })} />
        </label>
        <button type="button" className="admin-secondary-button" onClick={submitTake} disabled={busy}>تسجيل</button>
      </div>
      {(d?.taken.items.length ?? 0) === 0 ? <p>لم يأخذ أحد شيئاً في هذه الفترة.</p> : (
        <div className="admin-table-scroll">
          <table className={`admin-data-table ${styles.table}`} data-testid="consumption-rows">
            <thead><tr><th scope="col">التاريخ</th><th scope="col">الموظف</th><th scope="col">المنتج</th><th scope="col">الكمية</th><th scope="col">سعر الوحدة</th><th scope="col">المبلغ</th><th scope="col">التكلفة علينا</th><th scope="col" /></tr></thead>
            <tbody>
              {d?.taken.items.map((row) => <tr key={row.id}>
                <td>{formatDay(row.takenAt, timezone, digits)}</td>
                <td><strong>{row.staffName}</strong></td>
                <td>{row.productName}</td>
                <td className="admin-mono">{n(row.quantity)}</td>
                <td className="admin-mono">{m(row.unitPrice)}</td>
                <td className={`admin-mono${row.amount < 0 ? ` ${styles.negative}` : ''}`}>{m(row.amount)}</td>
                <td className={`admin-mono${row.cost < 0 ? ` ${styles.negative}` : ''}`}>{m(row.cost)}</td>
                <td>{row.isReversal ? 'عكس' : <Button variant="secondary" size="sm" onClick={async () => { const done = await run(() => reverseConsumption(token, row.id, 'عكس من الإدارة'), 'تم عكس الاستهلاك.'); if (done) setReload((x) => x + 1) }}>عكس</Button>}</td>
              </tr>)}
            </tbody>
          </table>
        </div>
      )}
      <p className={`admin-mono ${styles.total}`}>إجمالي ما أخذه الموظفون: {m(d?.taken.total ?? 0)}، وتكلفته علينا: {m(d?.taken.totalCost ?? 0)}</p>
    </div>
  )
}
