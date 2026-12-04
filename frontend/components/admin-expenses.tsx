'use client'

import { useMemo, useState } from 'react'
import { Plus } from 'lucide-react'
import { Alert } from '@/components/ui/alert'
import { PageHeader } from '@/components/ui/page-header'
import { useLoad } from '@/components/admin-common'
import { useToast } from '@/components/toast'
import { ErrorDetails } from '@/components/error-details'
import { rawErrorDetails } from '@/lib/error-details'
import { formatCurrency, formatDigits, type DigitMode } from '@/lib/admin-format'
import {
  getExpenseCategories,
  getExpenses,
  getConsumptions,
  getSalaries,
  recordConsumption,
  reverseConsumption,
  recordExpense,
  reverseExpense,
  setSalary,
  type ExpensePage,
  type MoneySource,
  type ConsumptionPage,
  type SalaryPage,
} from '@/lib/api-expenses'
import { listAllProducts, listUsers } from '@/lib/ghost-api'

type Props = { token: string; digits: DigitMode; timezone: string }

const pad = (n: number) => String(n).padStart(2, '0')
const localDay = (d: Date) => `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())}`
const dayStart = (d: string) => new Date(`${d}T00:00:00`).toISOString()
const dayEnd = (d: string) => { const x = new Date(`${d}T00:00:00`); x.setDate(x.getDate() + 1); return x.toISOString() }
const currentMonth = () => { const d = new Date(); return `${d.getFullYear()}-${pad(d.getMonth() + 1)}` }

function Stat({ label, value, hint, tone }: { label: string; value: string; hint?: string; tone?: 'good' | 'bad' }) {
  return <div className="admin-stat-card ui-card">
    <p>{label}</p>
    <strong className="admin-mono" style={tone ? { color: tone === 'good' ? 'var(--admin-green)' : 'var(--red-text, #b44b4b)' } : undefined}>{value}</strong>
    {hint && <p style={{ marginTop: 4 }}>{hint}</p>}
  </div>
}

/**
 * Expenses and salaries: every pound that leaves the shop under a named heading (salaries, rent, utilities, maintenance,
 * supplies or a heading the admin types), paid from the drawer or from outside it, plus each staff member's monthly salary.
 */
export function AdminExpenses({ token, digits }: Props) {
  const [from, setFrom] = useState(() => localDay(new Date(new Date().getFullYear(), new Date().getMonth(), 1)))
  const [to, setTo] = useState(() => localDay(new Date()))
  const [month, setMonth] = useState(() => currentMonth())
  const valid = !!from && !!to && to >= from

  const [form, setForm] = useState({ category: 'إيجار', amount: '', paidAt: localDay(new Date()), source: 'Outside' as MoneySource, staffUserId: '', note: '', coveredMonths: '1' })
  const [salaryForm, setSalaryForm] = useState({ staffUserId: '', amount: '' })
  const [takeForm, setTakeForm] = useState({ staffUserId: '', productId: '', quantity: '1' })
  const [busy, setBusy] = useState(false)
  const [message, setMessage] = useState<{ tone: 'good' | 'bad'; text: string; details?: string } | null>(null)
  const toast = useToast()
  const [reversing, setReversing] = useState<{ id: string; reason: string } | null>(null)
  const [reload, setReload] = useState(0)

  const state = useLoad<{ page: ExpensePage; salaries: SalaryPage; categories: string[]; staff: { id: string; name: string }[]; taken: ConsumptionPage; products: { id: string; name: string }[] } | null>(async () => {
    if (!valid) return null
    const [page, salaries, categories, users, taken, products] = await Promise.all([
      getExpenses(token, dayStart(from), dayEnd(to)),
      getSalaries(token, month),
      getExpenseCategories(token),
      listUsers(token, { role: 'Staff', pageSize: 100 }),
      getConsumptions(token, dayStart(from), dayEnd(to)),
      listAllProducts(token, undefined, false, true),
    ])
    return {
      page,
      salaries,
      categories,
      staff: (users.items ?? []).map((u) => ({ id: u.id, name: u.fullName || u.userName })),
      taken,
      products: (products ?? []).map((p) => ({ id: p.id, name: p.name })),
    }
  }, [token, from, to, month, reload])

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
    const forStaff = form.category.trim() === 'مرتبات' || form.category.trim() === 'سلف'
    if (forStaff && !form.staffUserId) { setMessage({ tone: 'bad', text: 'اختر الموظف لهذا البند.' }); return }
    if (!Number.isFinite(amount) || amount <= 0) { setMessage({ tone: 'bad', text: 'اكتب مبلغاً أكبر من صفر.' }); return }
    const done = await run(() => recordExpense(token, {
      category: form.category.trim(),
      amount,
      paidAt: dayStart(form.paidAt),
      source: form.source,
      staffUserId: forStaff ? form.staffUserId || null : null,
      note: form.note.trim() || null,
      coveredMonths: Math.min(36, Math.max(1, Math.floor(Number(form.coveredMonths)) || 1)),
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

  async function submitSalary() {
    const amount = Number(salaryForm.amount)
    if (!salaryForm.staffUserId) { setMessage({ tone: 'bad', text: 'اختر الموظف.' }); return }
    if (!Number.isFinite(amount) || amount < 0) { setMessage({ tone: 'bad', text: 'اكتب مبلغاً صحيحاً للمرتب.' }); return }
    const done = await run(() => setSalary(token, salaryForm.staffUserId, amount, `${month}-01`), 'تم تعيين المرتب الشهري.')
    if (done) setSalaryForm({ staffUserId: '', amount: '' })
  }

  return (
    <div className="admin-page-content">
      <PageHeader title="المصروفات والمرتبات" description="كل مبلغ يخرج من المكان تحت بند: مرتبات، إيجار، صيانة، مستلزمات أو بند تكتبه." />

      {message && <Alert variant={message.tone === 'good' ? 'success' : 'warning'}><div>{message.text}<ErrorDetails text={message.details} /></div></Alert>}
      {state.error && <Alert variant="warning">{state.error}</Alert>}

      <div className="admin-table-tools" style={{ marginTop: 12 }}>
        <label className="admin-filter">من <input type="date" value={from} onChange={(e) => setFrom(e.target.value)} /></label>
        <label className="admin-filter">إلى <input type="date" value={to} onChange={(e) => setTo(e.target.value)} /></label>
      </div>

      <div className="admin-stat-grid" data-testid="expense-totals">
        <Stat label="إجمالي المصروفات" value={m(d?.page.total ?? 0)} hint="الشهر المختار" />
        <Stat label="مدفوع من الخزينة" value={m(d?.page.drawerTotal ?? 0)} hint="يظهر في إغلاق الشيفت" />
        <Stat label="مدفوع من برة الخزينة" value={m(d?.page.outsideTotal ?? 0)} hint="من فلوس الشهر" />
        <Stat label="متبقي المرتبات" value={m(d?.salaries.totalRemaining ?? 0)} hint="الشهر الحالي" tone={(d?.salaries.totalRemaining ?? 0) > 0 ? 'bad' : 'good'} />
      </div>

      <div className="admin-table-card ui-card">
        <h3>إضافة مصروف</h3>
        <div className="admin-form-grid">
          <label>البند
            <select value={form.category} onChange={(e) => setForm({ ...form, category: e.target.value })}>
              {(d?.categories ?? ['مرتبات', 'إيجار', 'كهرباء ومياه', 'صيانة وتصليح', 'مستلزمات', 'سلف', 'أخرى']).map((c) => <option key={c} value={c}>{c}</option>)}
            </select>
          </label>
          <label>المبلغ (ج.م)
            <input inputMode="decimal" value={form.amount} onChange={(e) => setForm({ ...form, amount: e.target.value })} placeholder="0" />
          </label>
          <label>التاريخ
            <input type="date" value={form.paidAt} onChange={(e) => setForm({ ...form, paidAt: e.target.value })} />
          </label>
          <label>مصدر الدفع
            <select value={form.source} onChange={(e) => setForm({ ...form, source: e.target.value as MoneySource })}>
              <option value="Outside">من برة (جيب المالك / بنك)</option>
              <option value="Drawer">من درج الشيفت المفتوح</option>
              <option value="Treasury">من الخزنة المحصّلة</option>
            </select>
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
          <label>ملاحظة
            <input value={form.note} onChange={(e) => setForm({ ...form, note: e.target.value })} placeholder="اختياري" />
          </label>
        </div>
        <button type="button" className="admin-primary-button" onClick={submitExpense} disabled={busy} style={{ marginTop: 10 }}>
          <Plus size={14} aria-hidden="true" /> تسجيل المصروف
        </button>
      </div>

      <h3>المصروفات في الفترة</h3>
      {state.loading && <p>جارٍ التحميل…</p>}
      {!state.loading && (d?.page.items.length ?? 0) === 0 ? <p>لا توجد مصروفات مسجلة في هذه الفترة.</p> : (
        <div className="admin-table-scroll">
          <table className="admin-data-table" data-testid="expense-rows">
            <thead><tr><th scope="col">التاريخ</th><th scope="col">البند</th><th scope="col">المبلغ</th><th scope="col">المصدر</th><th scope="col">الموظف</th><th scope="col">ملاحظة</th><th scope="col" /></tr></thead>
            <tbody>
              {d?.page.items.map((row) => <tr key={row.id}>
                <td>{new Date(row.paidAt).toLocaleDateString('ar-EG-u-nu-latn')}</td>
                <td><strong>{row.category}</strong></td>
                <td className="admin-mono" style={row.amount < 0 ? { color: 'var(--red-text, #b44b4b)' } : undefined}>{m(row.amount)}</td>
                <td>{row.source === 'Drawer' ? 'من الدرج' : row.source === 'Treasury' ? 'من الخزنة' : 'من برة'}</td>
                <td>{row.staffName ?? '—'}</td>
                <td>{row.note ?? '—'}</td>
                <td>{row.isReversal ? 'عكس' : (
                  reversing?.id === row.id
                    ? <span style={{ display: 'inline-flex', gap: 6 }}>
                        <input value={reversing.reason} onChange={(e) => setReversing({ id: row.id, reason: e.target.value })} placeholder="سبب العكس" style={{ width: 110 }} />
                        <button type="button" onClick={async () => { const done = await run(() => reverseExpense(token, row.id, reversing.reason), 'تم عكس المصروف.'); if (done) setReversing(null) }}>تأكيد</button>
                      </span>
                    : <button type="button" onClick={() => setReversing({ id: row.id, reason: '' })}>عكس</button>
                )}</td>
              </tr>)}
            </tbody>
          </table>
        </div>
      )}

      <h3>المصروفات حسب البند</h3>
      {(d?.page.byCategory.length ?? 0) === 0 ? <p>لا توجد بيانات.</p> : (
        <div className="admin-table-scroll">
          <table className="admin-data-table" data-testid="expense-categories">
            <thead><tr><th scope="col">البند</th><th scope="col">العدد</th><th scope="col">الإجمالي</th></tr></thead>
            <tbody>{d?.page.byCategory.map((c) => <tr key={c.category}><td>{c.category}</td><td className="admin-mono">{n(c.count)}</td><td className="admin-mono">{m(c.amount)}</td></tr>)}</tbody>
          </table>
        </div>
      )}

      <h3>المرتبات</h3>
      <div className="admin-table-tools">
        <label className="admin-filter">الشهر <input type="month" value={month} onChange={(e) => setMonth(e.target.value)} /></label>
        <label className="admin-filter">تعيين مرتب
          <select value={salaryForm.staffUserId} onChange={(e) => setSalaryForm({ ...salaryForm, staffUserId: e.target.value })}>
            <option value="">اختر الموظف</option>
            {staffOptions.map((s) => <option key={s.id} value={s.id}>{s.name}</option>)}
          </select>
        </label>
        <label className="admin-filter">المبلغ
          <input inputMode="decimal" value={salaryForm.amount} onChange={(e) => setSalaryForm({ ...salaryForm, amount: e.target.value })} placeholder="0" style={{ width: 90 }} />
        </label>
        <button type="button" className="admin-secondary-button" onClick={submitSalary} disabled={busy}>حفظ المرتب</button>
      </div>
      {(d?.salaries.items.length ?? 0) === 0 ? <p>لا يوجد موظفون.</p> : (
        <div className="admin-table-scroll">
          <table className="admin-data-table" data-testid="salary-rows">
            <thead><tr><th scope="col">الموظف</th><th scope="col">المرتب</th><th scope="col">المدفوع</th><th scope="col">السلف</th><th scope="col">المتبقي</th></tr></thead>
            <tbody>
              {d?.salaries.items.map((s) => <tr key={s.staffUserId}>
                <td><strong>{s.name}</strong></td>
                <td className="admin-mono">{m(s.monthlyAmount)}</td>
                <td className="admin-mono">{m(s.paid)}</td>
                <td className="admin-mono">{m(s.advances)}</td>
                <td className="admin-mono" style={s.remaining > 0 ? { color: 'var(--red-text, #b44b4b)' } : undefined}>{m(s.remaining)}</td>
              </tr>)}
            </tbody>
          </table>
        </div>
      )}

      <h3>اللي أخده الموظفون</h3>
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
          <input data-testid="consumption-qty" inputMode="decimal" value={takeForm.quantity} onChange={(e) => setTakeForm({ ...takeForm, quantity: e.target.value })} style={{ width: 70 }} />
        </label>
        <button type="button" className="admin-secondary-button" onClick={submitTake} disabled={busy}>تسجيل</button>
      </div>
      {(d?.taken.items.length ?? 0) === 0 ? <p>لم يأخذ أحد شيئاً في هذه الفترة.</p> : (
        <div className="admin-table-scroll">
          <table className="admin-data-table" data-testid="consumption-rows">
            <thead><tr><th scope="col">التاريخ</th><th scope="col">الموظف</th><th scope="col">المنتج</th><th scope="col">الكمية</th><th scope="col">سعر الوحدة</th><th scope="col">المبلغ</th><th scope="col">التكلفة علينا</th><th scope="col" /></tr></thead>
            <tbody>
              {d?.taken.items.map((row) => <tr key={row.id}>
                <td>{new Date(row.takenAt).toLocaleDateString('ar-EG-u-nu-latn')}</td>
                <td><strong>{row.staffName}</strong></td>
                <td>{row.productName}</td>
                <td className="admin-mono">{n(row.quantity)}</td>
                <td className="admin-mono">{m(row.unitPrice)}</td>
                <td className="admin-mono" style={row.amount < 0 ? { color: 'var(--red-text, #b44b4b)' } : undefined}>{m(row.amount)}</td>
                <td className="admin-mono" style={row.cost < 0 ? { color: 'var(--red-text, #b44b4b)' } : undefined}>{m(row.cost)}</td>
                <td>{row.isReversal ? 'عكس' : <button type="button" onClick={async () => { const done = await run(() => reverseConsumption(token, row.id, 'عكس من الإدارة'), 'تم عكس الاستهلاك.'); if (done) setReload((x) => x + 1) }}>عكس</button>}</td>
              </tr>)}
            </tbody>
          </table>
        </div>
      )}
      <p className="admin-mono">إجمالي ما أخذه الموظفون: {m(d?.taken.total ?? 0)}، وتكلفته علينا: {m(d?.taken.totalCost ?? 0)}</p>
    </div>
  )
}
