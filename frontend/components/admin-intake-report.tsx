'use client'

import { formatMoney as money } from '@/lib/money'
import { useState } from 'react'
import { Alert } from '@/components/ui/alert'
import { getIntakeReport, type IntakeReportRow } from '@/lib/ghost-api'
import { sumMoney } from '@/lib/money-sum'
import { DateField } from '@/components/date-field'

const dayStart = (d: string) => new Date(`${d}T00:00:00`).toISOString()
const dayEnd = (d: string) => { const x = new Date(`${d}T00:00:00`); x.setDate(x.getDate() + 1); return x.toISOString() }
const today = () => { const d = new Date(); const p = (n: number) => String(n).padStart(2, '0'); return `${d.getFullYear()}-${p(d.getMonth() + 1)}-${p(d.getDate())}` }

/** Admin report: stock intake per employee and product for a date range (corrections are netted by the server). */
export function AdminIntakeReport({ token, timezone = 'Africa/Cairo' }: { token: string; timezone?: string }) {
  const [from, setFrom] = useState(today())
  const [to, setTo] = useState(today())
  const [rows, setRows] = useState<IntakeReportRow[] | null>(null)
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')

  async function load() {
    if (!from || !to || to < from) { setError('اختر فترة صحيحة.'); return }
    setBusy(true); setError('')
    try { setRows(await getIntakeReport(token, dayStart(from), dayEnd(to))) }
    catch (e) { setError(e instanceof Error ? e.message : 'تعذر تحميل تقرير التوريد.') }
    finally { setBusy(false) }
  }

  const totalCost = sumMoney((rows ?? []).map((r) => r.cost))
  const byUser = new Map<string, { name: string; ops: number; qty: number; costs: number[] }>()
  for (const r of rows ?? []) {
    const u = byUser.get(r.userId) ?? { name: r.userName ?? 'غير معروف', ops: 0, qty: 0, costs: [] }
    if (r.userName) u.name = r.userName
    u.ops += r.operations; u.qty += r.quantity; u.costs.push(r.cost)
    byUser.set(r.userId, u)
  }
  const num = (v: number) => new Intl.NumberFormat('ar-EG-u-nu-latn').format(v)

  return (
    <div className="admin-page-content" style={{ paddingTop: 0 }}>
      <section className="panel" aria-label="تقرير التوريد" data-testid="intake-report">
        <div className="panel-heading"><div><h2>تقرير التوريد</h2><p>ما سجّله كل موظف من توريدات خلال الفترة المختارة</p></div></div>
        <div className="admin-table-tools">
          <DateField label="من" ariaLabel="من" value={from} timezone={timezone} onChange={setFrom} />
          <DateField label="إلى" ariaLabel="إلى" value={to} timezone={timezone} onChange={setTo} />
          <button type="button" className="admin-secondary-button" disabled={busy} onClick={() => void load()}>{busy ? 'جارٍ التحميل…' : 'عرض'}</button>
        </div>
        {error && <Alert variant="warning">{error}</Alert>}
        {rows && rows.length === 0 && <p className="subheading">لا توجد توريدات في هذه الفترة.</p>}
        {rows && rows.length > 0 && (
          <>
            <h3 className="admin-subtitle">حسب الموظف</h3>
            <div className="admin-table-scroll"><table className="admin-data-table">
              <thead><tr><th>الموظف</th><th>عدد العمليات</th><th>الكمية</th><th>التكلفة</th></tr></thead>
              <tbody>{[...byUser.entries()].map(([id, u]) => <tr key={id}><td><strong>{u.name}</strong></td><td className="admin-mono">{num(u.ops)}</td><td className="admin-mono">{num(u.qty)}</td><td className="admin-mono">{money(sumMoney(u.costs))}</td></tr>)}</tbody>
            </table></div>
            <h3 className="admin-subtitle">حسب المنتج</h3>
            <div className="admin-table-scroll"><table className="admin-data-table">
              <thead><tr><th>المنتج</th><th>النوع</th><th>الموظف</th><th>عدد العمليات</th><th>الكمية</th><th>التكلفة</th></tr></thead>
              <tbody>{rows.map((r) => <tr key={`${r.userId}-${r.productId}`}><td><strong>{r.productName}</strong></td><td><span className="ui-badge ui-badge--neutral">{r.isIngredient ? 'خامة' : 'منتج'}</span></td><td>{r.userName ?? 'غير معروف'}</td><td className="admin-mono">{num(r.operations)}</td><td className="admin-mono">{num(r.quantity)}</td><td className="admin-mono">{money(r.cost)}</td></tr>)}</tbody>
              <tfoot>
                <tr><td colSpan={5}><strong>إجمالي الخامات</strong></td><td className="admin-mono" data-testid="report-ingredients-total"><strong>{money(sumMoney(rows.filter((r) => r.isIngredient).map((r) => r.cost)))}</strong></td></tr>
                <tr><td colSpan={5}><strong>إجمالي المنتجات</strong></td><td className="admin-mono" data-testid="report-products-total"><strong>{money(sumMoney(rows.filter((r) => !r.isIngredient).map((r) => r.cost)))}</strong></td></tr>
                <tr><td colSpan={5}><strong>الإجمالي</strong></td><td className="admin-mono"><strong>{money(totalCost)}</strong></td></tr>
              </tfoot>
            </table></div>
          </>
        )}
      </section>
    </div>
  )
}
