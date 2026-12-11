'use client'

import Link from 'next/link'
import { useState } from 'react'
import { PageHeader } from '@/components/ui/page-header'
import { Badge } from '@/components/ui/badge'
import { Empty } from '@/components/ui/empty'
import { Status, useLoad } from '@/components/admin-common'
import { formatCurrency, type DigitMode } from '@/lib/admin-format'
import { getDebtPeople, getDebts } from '@/lib/api-debts'
import { AdminManualDebts } from '@/components/admin-manual-debts'
import { AdminPersonTakes } from '@/components/admin-person-takes'
import { AdminCustomers } from '@/components/admin-customers'

type Props = { token: string; digits: DigitMode; timezone: string }

const statusLabel: Record<string, string> = { Open: 'غير مسدد', Partial: 'مسدد جزئيًا', Settled: 'مسدد بالكامل' }

/** Who owes the venue: one row per person with one total over every source (owner, 3 Dec 23:36), and the per-invoice ledger. */
export function AdminDebts({ token, digits, timezone }: Props) {
  const [tab, setTab] = useState<'people' | 'invoices'>('people')
  const [status, setStatus] = useState('')
  const [search, setSearch] = useState('')
  const [tick, setTick] = useState(0)
  const m = (v: number) => formatCurrency(v, digits)

  const people = useLoad(() => getDebtPeople(token, search), [token, search, tick])
  const list = useLoad(() => getDebts(token, { status: status || undefined, search: search.trim() || undefined }), [token, status, search, tick])

  const peopleTotal = (people.data ?? []).reduce((sum, p) => sum + p.remaining, 0)

  return <div className="admin-page-content">
    <PageHeader title="الديون" description="لكل شخص إجمالي واحد يجمع كل ما عليه، وتحته بيان بكل مصدر. سداد الشخص يخصم من أقدم مصدر أولًا، ويدخل في درج الشيفت المفتوح." />

    <div className="admin-tabs no-print" role="tablist" aria-label="عرض الديون">
      <button type="button" role="tab" aria-selected={tab === 'people'} className={tab === 'people' ? 'is-active' : ''} onClick={() => setTab('people')}>بالأشخاص</button>
      <button type="button" role="tab" aria-selected={tab === 'invoices'} className={tab === 'invoices' ? 'is-active' : ''} onClick={() => setTab('invoices')}>بالفواتير</button>
    </div>

    <div className="admin-table-tools no-print">
      <input value={search} onChange={(e) => setSearch(e.target.value)} placeholder="ابحث بالاسم أو رقم الفاتورة" aria-label="بحث في الديون" />
      {tab === 'invoices' && <select value={status} onChange={(e) => setStatus(e.target.value)} aria-label="حالة الدين">
        <option value="">كل الحالات</option><option value="Open">غير مسدد</option><option value="Partial">مسدد جزئيًا</option><option value="Settled">مسدد بالكامل</option>
      </select>}
    </div>

    {tab === 'people' ? <>
      <Status loading={people.loading} error={people.error} errorDetails={people.errorDetails} />
      {people.data && <>
        <div className="admin-stat-grid admin-stat-grid--three">
          <div className="admin-stat-card ui-card"><p>إجمالي المستحق على الأشخاص</p><strong className="admin-mono" data-testid="people-debt-total">{m(peopleTotal)}</strong></div>
          <div className="admin-stat-card ui-card"><p>عدد الأشخاص المدينين</p><strong className="admin-mono">{people.data.length}</strong></div>
        </div>
        {people.data.length === 0 ? <Empty title="لا توجد ديون على أحد" description="تظهر هنا الفواتير التي دُفع جزء منها، والديون المكتوبة يدويًا." /> : people.data.map((p) => <div key={p.key} className="calm-device-row" data-testid="person-debt-row">
          <strong>{p.name} <span className="calm-device-rate">· {p.sources.length === 1 ? 'مصدر واحد' : `${p.sources.length} مصادر`}</span></strong>
          <span className="admin-mono" data-testid="person-row-remaining"><strong>{m(p.remaining)}</strong></span>
          <span className="calm-device-rate admin-mono">من <span data-testid="person-row-total">{m(p.total)}</span></span>
          <Link className="ui-button ui-button--secondary ui-button--sm" href={`/admin/debts/${encodeURIComponent(p.key)}`}>تفاصيل وسداد</Link>
        </div>)}
      </>}
    </> : <>
      <Status loading={list.loading} error={list.error} errorDetails={list.errorDetails} />
      {list.data && <>
        <div className="admin-stat-grid admin-stat-grid--three">
          <div className="admin-stat-card ui-card"><p>إجمالي المستحق على العملاء</p><strong className="admin-mono" data-testid="debt-total">{m(list.data.totalOutstanding)}</strong></div>
          <div className="admin-stat-card ui-card"><p>عدد الديون المفتوحة</p><strong className="admin-mono">{list.data.openCount}</strong></div>
        </div>
        {list.data.items.length === 0 ? <Empty title="لا توجد ديون مسجلة" description="تظهر هنا الفواتير التي دُفع جزء منها فقط." /> : list.data.items.map((x) => <div key={x.saleId} className="calm-device-row" data-testid="debt-row">
          <strong>{x.customerName} <span className="calm-device-rate">· <bdi>{x.invoiceNumber}</bdi></span></strong>
          <span className="admin-mono"><strong>{m(x.remaining)}</strong></span>
          <Badge tone={x.status === 'Settled' ? 'success' : 'warning'}>{statusLabel[x.status] ?? x.status}</Badge>
          <Link className="ui-button ui-button--secondary ui-button--sm" href={`/admin/debts/${encodeURIComponent(`sale:${x.saleId}`)}`}>تفاصيل وسداد</Link>
        </div>)}
      </>}
    </>}

    <AdminCustomers token={token} />
    <AdminManualDebts token={token} digits={digits} />
    <AdminPersonTakes token={token} digits={digits} timezone={timezone} />
  </div>
}
