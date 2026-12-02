'use client'

import { useState } from 'react'
import { PageHeader } from '@/components/ui/page-header'
import { Status, useLoad } from '@/components/admin-common'
import { formatCurrency, type DigitMode } from '@/lib/admin-format'
import { getShiftReport } from '@/lib/ghost-api'
import { summarizeCollections } from '@/lib/collections'

type Props = { token: string; digits: DigitMode; timezone: string }

const pad = (n: number) => String(n).padStart(2, '0')
const localDay = (d: Date) => `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())}`
const daysAgo = (n: number) => { const d = new Date(); d.setDate(d.getDate() - n); return d }
const dayStart = (d: string) => new Date(`${d}T00:00:00`).toISOString()
const dayEnd = (d: string) => { const x = new Date(`${d}T00:00:00`); x.setDate(x.getDate() + 1); return x.toISOString() }

const OUT_LABELS: Record<string, string> = { withdrawals: 'مسحوبات العاملين', expenses: 'مصروفات', supplierPayments: 'دفعات موردين', stockPurchases: 'مشتريات مخزون', refunds: 'مرتجعات' }

/** What came into the drawers and what went out in a period, from the recorded shifts. Read only. */
export function AdminCollections({ token, digits }: Props) {
  const [from, setFrom] = useState(() => localDay(daysAgo(29)))
  const [to, setTo] = useState(() => localDay(new Date()))
  const valid = !!from && !!to && to >= from
  const state = useLoad(async () => (valid ? summarizeCollections(await getShiftReport(token, dayStart(from), dayEnd(to))) : null), [token, from, to])
  const m = (v: number) => formatCurrency(v, digits)
  const s = state.data

  return <div className="admin-page-content">
    <PageHeader title="التحصيل" />
    <div className="admin-table-tools no-print">
      <label>من<input type="date" value={from} onChange={(e) => setFrom(e.target.value)} aria-label="من" /></label>
      <label>إلى<input type="date" value={to} onChange={(e) => setTo(e.target.value)} aria-label="إلى" /></label>
    </div>
    <Status loading={state.loading} error={state.error} errorDetails={state.errorDetails} />
    {s && <>
      <div className="admin-stat-grid">
        <div className="admin-stat-card ui-card" data-testid="collections-drawers"><p>المبلغ الحالي في الأدراج المفتوحة</p><strong className="admin-mono">{m(s.openDrawers)}</strong></div>
        <div className="admin-stat-card ui-card" data-testid="collections-collected"><p>المحصّل في الفترة</p><strong className="admin-mono">{m(s.collected)}</strong></div>
        <div className="admin-stat-card ui-card" data-testid="collections-out"><p>الخارج من الدرج</p><strong className="admin-mono">{m(s.totalOut)}</strong></div>
        <div className="admin-stat-card ui-card" data-testid="collections-net"><p>الصافي</p><strong className="admin-mono">{m(s.net)}</strong></div>
      </div>
      <ul className="calm-invoice-lines" data-testid="collections-lines">
        <li><strong className="admin-mono">{m(s.salesCash)}</strong><p>مبيعات نقدية</p></li>
        {s.debtPayments > 0 && <li><strong className="admin-mono">{m(s.debtPayments)}</strong><p>سداد ديون</p></li>}
        {s.outs.filter((o) => o.amount > 0).map((o) => <li key={o.key}><strong className="admin-mono">−{m(o.amount)}</strong><p>{OUT_LABELS[o.key]}</p></li>)}
      </ul>
    </>}
  </div>
}
