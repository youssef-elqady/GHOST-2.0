'use client'

import { useEffect, useMemo, useState } from 'react'
import Link from 'next/link'
import { DateField } from '@/components/date-field'
import { ArrowRight, Download, Printer, Search, Truck, X } from 'lucide-react'
import { PageHeader } from '@/components/ui/page-header'
import { Status, useLoad, when } from '@/components/admin-common'
import { downloadCsv, toCsv } from '@/lib/csv'
import { sumMoney, toMoney2 } from '@/lib/money-sum'
import { formatCurrency, formatDigits, todayYmd, type DigitMode } from '@/lib/admin-format'
import { AdminSupplierPayments } from '@/components/admin-supplier-payments'
import { ErrorDetails } from '@/components/error-details'
import { rawErrorDetails } from '@/lib/error-details'
import { getSupplierBalances, getSupplierDetail, getSuppliers, supplierSlug, type SupplierDetail, type SupplierPage, type SupplierReceiptRow, type SupplierRow } from '@/lib/api-suppliers'
import { pageCount } from '@/lib/pagination'
import { Card } from '@/components/ui/card'
import { Grid } from '@/components/ui/grid'
import { Button } from '@/components/ui/button'
import styles from '@/components/admin-suppliers.module.css'

type Props = { token: string; digits: DigitMode; timezone: string }

const pad = (n: number) => String(n).padStart(2, '0')
// Venue days (Africa/Cairo), not the browser's: see admin-expenses for why.
const localDay = (d: Date, timezone: string) => todayYmd(timezone, d)
const dayStart = (d: string) => new Date(`${d}T00:00:00`).toISOString()
const dayEnd = (d: string) => { const x = new Date(`${d}T00:00:00`); x.setDate(x.getDate() + 1); return x.toISOString() }
const defaultFrom = (timezone: string) => { const d = new Date(); d.setDate(d.getDate() - 89); return localDay(d, timezone) }
const today = (timezone: string) => todayYmd(timezone)
const statusAr = (s: string) => s === 'Approved' ? 'معتمد' : s === 'Pending' ? 'بانتظار المراجعة' : s === 'Rejected' ? 'مرفوض' : s

/** Date range picker shared by the list and the supplier report. Clearing both boxes means "all time". */
function useRange(timezone: string, digits: DigitMode) {
  const [from, setFrom] = useState(() => defaultFrom(timezone))
  const [to, setTo] = useState(() => today(timezone))
  const valid = (!from || !to || to >= from)
  const picker = <div className={`admin-table-tools no-print ${styles.tools}`}>
    <DateField label="من" ariaLabel="من تاريخ" value={from} timezone={timezone} digits={digits} onChange={setFrom} />
    <DateField label="إلى" ariaLabel="إلى تاريخ" value={to} timezone={timezone} digits={digits} onChange={setTo} />
    <button type="button" className="admin-secondary-button" onClick={() => { setFrom(''); setTo('') }}>كل الفترة</button>
    {!valid && <span role="alert" className="admin-login-error">اختر فترة صحيحة.</span>}
  </div>
  return {
    picker,
    valid,
    label: `${from || 'البداية'}_${to || 'الآن'}`,
    rangeFrom: valid && from ? dayStart(from) : undefined,
    rangeTo: valid && to ? dayEnd(to) : undefined,
  }
}

function useDebounced(value: string, ms = 250) {
  const [debounced, setDebounced] = useState(value)
  useEffect(() => { const t = setTimeout(() => setDebounced(value), ms); return () => clearTimeout(t) }, [value, ms])
  return debounced
}

function Stat({ label, value, hint, mono = true }: { label: string; value: string; hint?: string; mono?: boolean }) {
  return <Card density="compact" className={`admin-stat-card ${styles.stat}`}>
    <div className={`admin-stat-top ${styles.statTop}`}><span className={`admin-stat-icon ${styles.statIcon}`}><Truck aria-hidden="true" /></span></div>
    <p>{label}</p>
    <strong className={mono ? 'admin-mono' : styles.statText}>{value}</strong>
    {hint && <p className={styles.statHint}>{hint}</p>}
  </Card>
}

/** Admin supplier ledger: every supplier that appears on a stock receipt, with money, units and dates. */
export function AdminSuppliers({ token, digits, timezone }: Props) {
  const r = useRange(timezone, digits)
  const [search, setSearch] = useState('')
  const debounced = useDebounced(search)
  // Selection keeps the row as it was when picked, so a total survives paging.
  const [selected, setSelected] = useState<Record<string, SupplierRow>>({})
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')
  const [errorDetails, setErrorDetails] = useState<string | undefined>()

  // A new filter starts again from page 1 without an effect that would render twice.
  const filterKey = `${r.rangeFrom ?? ''}|${r.rangeTo ?? ''}|${debounced.trim()}`
  const [pageState, setPageState] = useState({ key: filterKey, page: 1 })
  const page = pageState.key === filterKey ? pageState.page : 1
  const setPage = (next: number) => setPageState({ key: filterKey, page: Math.max(1, next) })

  const state = useLoad<SupplierPage | null>(
    () => (r.valid ? getSuppliers(token, { search: debounced.trim() || undefined, from: r.rangeFrom, to: r.rangeTo, page, pageSize: 25 }) : Promise.resolve(null)),
    [token, debounced, r.rangeFrom, r.rangeTo, page])
  const balances = useLoad(() => getSupplierBalances(token), [token])

  const data = state.data
  const rows = useMemo(() => data?.items ?? [], [data])
  const m = (v: number) => formatCurrency(v, digits)
  const n = (v: number) => formatDigits(new Intl.NumberFormat('en-US', { maximumFractionDigits: 2 }).format(v), digits)

  const picked = useMemo(() => Object.values(selected), [selected])
  const pickedTotals = useMemo(() => ({
    receipts: picked.reduce((acc, x) => acc + x.receiptCount, 0),
    units: picked.reduce((acc, x) => acc + x.unitCount, 0),
    cost: sumMoney(picked.map((x) => x.totalCost)),
    pending: sumMoney(picked.map((x) => x.pendingCost)),
  }), [picked])

  const toggle = (row: SupplierRow) => setSelected((s) => { const next = { ...s }; if (next[row.key]) delete next[row.key]; else next[row.key] = row; return next })
  const allOnPage = rows.length > 0 && rows.every((x) => selected[x.key])

  async function exportCsv() {
    if (!r.valid) return
    setBusy(true); setError(''); setErrorDetails(undefined)
    try {
      // Every supplier in the range, not only the visible page. Capped so the browser never hangs on a huge export.
      const collected: SupplierRow[] = []
      let pageNo = 1
      let totalCost = 0
      let totalUnits = 0
      for (; pageNo <= 20; pageNo++) {
        const chunk = await getSuppliers(token, { search: debounced.trim() || undefined, from: r.rangeFrom, to: r.rangeTo, page: pageNo, pageSize: 100 })
        collected.push(...chunk.items)
        totalCost = chunk.totalCost
        totalUnits = chunk.totalUnitCount
        if (collected.length >= chunk.totalCount || chunk.items.length === 0) break
      }
      const body = collected.map((x) => [x.name, x.receiptCount, x.unitCount, toMoney2(x.totalCost), toMoney2(x.approvedCost), toMoney2(x.pendingCost), toMoney2(x.rejectedCost), x.lastReceivedAt ? when(x.lastReceivedAt, timezone) : '—'])
      body.push(['الإجمالي', collected.reduce((s, x) => s + x.receiptCount, 0), totalUnits, toMoney2(totalCost), '', '', '', ''])
      downloadCsv(`ghost-suppliers-${r.label}`, toCsv(['المورد', 'عدد التوريدات', 'الكمية المستلمة', 'الإجمالي', 'معتمد', 'معلق', 'مرفوض', 'آخر توريد'], body))
    } catch (e) { setError(e instanceof Error ? e.message : 'تعذر تصدير الملف.'); setErrorDetails(rawErrorDetails(e)) }
    finally { setBusy(false) }
  }

  return <div className={`admin-page-content ${styles.screen}`}>
    <PageHeader title="الموردون" description="كل مورد تعاملنا معه من توريدات المخزون: ما أخذناه منه، الكمية، المبالغ، وآخر توريد. الأسماء تُجمع من التوريدات نفسها." />
    <AdminSupplierPayments token={token} digits={digits} timezone={timezone} />
    {r.picker}
    <div className={`admin-table-tools no-print ${styles.tools}`}>
      <span className={`admin-search ${styles.search}`}><Search aria-hidden="true" /><input value={search} onChange={(e) => setSearch(e.target.value)} placeholder="ابحث باسم المورد" aria-label="بحث عن مورد" /></span>
      <button type="button" className="admin-secondary-button" disabled={busy || !r.valid} onClick={() => void exportCsv()}><Download aria-hidden="true" />تصدير Excel (CSV)</button>
      <button type="button" className="admin-secondary-button" onClick={() => window.print()}><Printer aria-hidden="true" />طباعة / PDF</button>
    </div>
    {error && <p role="alert" className="admin-login-error">{error}<ErrorDetails text={errorDetails} /></p>}
    <Status loading={state.loading} error={state.error} />

    {data && <>
      <Grid columns={3} gap={3} className={styles.stats}>
        <Stat label="عدد الموردين" value={n(data.totalCount)} hint="في الفترة المحددة" />
        <Stat label="إجمالي المبالغ" value={m(data.totalCost)} hint="معتمد + بانتظار المراجعة، في الفترة المحددة" />
        <Stat label="إجمالي الكميات" value={n(data.totalUnitCount)} hint={`${n(data.totalReceiptCount)} توريد في الفترة المحددة`} />
      </Grid>
      {/* The cards above count stock receipts inside the date range. What the shop still owes a supplier is a different
          figure over all time, so it is repeated here with its own wording instead of being read against them. */}
      {balances.data && <p className={`subheading ${styles.note}`} data-testid="supplier-outstanding-all-time">المستحق على الموردين بكل الفترات: {m(balances.data.totalBalance)} (مش الفترة المحددة)</p>}

      {picked.length > 0 && <div className={`panel ${styles.selection}`} role="status" data-testid="supplier-selection-total">
        <div className="panel-heading"><div><h2>تجميع المحدد</h2><p>مجموع الموردين المختارين في هذه الصفحة</p></div><button type="button" className="admin-secondary-button" onClick={() => setSelected({})}><X aria-hidden="true" />مسح التحديد</button></div>
        <dl>
          <div><dt>موردون محددون</dt><dd className="admin-mono">{n(picked.length)}</dd></div>
          <div><dt>عدد التوريدات</dt><dd className="admin-mono">{n(pickedTotals.receipts)}</dd></div>
          <div><dt>الكمية المستلمة</dt><dd className="admin-mono">{n(pickedTotals.units)}</dd></div>
          <div><dt>الإجمالي</dt><dd className="admin-mono" data-testid="supplier-selection-cost">{m(pickedTotals.cost)}</dd></div>
          <div><dt>منها بانتظار المراجعة</dt><dd className="admin-mono">{m(pickedTotals.pending)}</dd></div>
        </dl>
      </div>}

      {rows.length === 0 ? <p>لا يوجد موردون في هذه الفترة.</p> : <div className="admin-table-card ui-card">
        <div className="admin-table-scroll"><table className={`admin-data-table ${styles.table}`}>
          <thead><tr>
            <th scope="col" className={styles.check}><input type="checkbox" aria-label="تحديد كل الموردين في الصفحة" checked={allOnPage} onChange={() => setSelected(allOnPage ? {} : Object.fromEntries(rows.map((x) => [x.key, x])))} /></th>
            <th scope="col">المورد</th><th scope="col">التوريدات</th><th scope="col">الكمية</th><th scope="col">الإجمالي</th><th scope="col">معتمد</th><th scope="col">بانتظار المراجعة</th><th scope="col">مرفوض</th><th scope="col">آخر توريد</th>
          </tr></thead>
          <tbody>{rows.map((x) => <tr key={x.key || 'none'} data-testid="supplier-row">
            <td className={styles.check}><input type="checkbox" aria-label={`تحديد ${x.name}`} checked={!!selected[x.key]} onChange={() => toggle(x)} /></td>
            <td><Link href={`/admin/suppliers/${supplierSlug(x.isUnassigned ? '' : x.name)}`}><strong>{x.name}</strong></Link>{x.isUnassigned && <span className={`admin-row-status ${styles.unnamed}`}>بدون اسم</span>}</td>
            <td className="admin-mono">{n(x.receiptCount)}</td>
            <td className="admin-mono">{n(x.unitCount)}</td>
            <td className="admin-mono"><strong>{m(x.totalCost)}</strong></td>
            <td className="admin-mono">{m(x.approvedCost)}</td>
            <td className="admin-mono">{x.pendingCost > 0 ? `${m(x.pendingCost)} · ${n(x.pendingCount)}` : '—'}</td>
            <td className="admin-mono">{x.rejectedCost > 0 ? `${m(x.rejectedCost)} · ${n(x.rejectedCount)}` : '—'}</td>
            <td>{x.lastReceivedAt ? when(x.lastReceivedAt, timezone) : '—'}</td>
          </tr>)}</tbody>
        </table></div>
        <div className="admin-table-pagination">
          <span>صفحة {n(data.page)} من {n(pageCount(data.totalCount, data.pageSize, rows.length))} · {n(data.totalCount)} مورد</span>
          <div>
            <Button variant="secondary" size="sm" disabled={data.page <= 1} onClick={() => setPage(page - 1)}>السابق</Button>
            <Button variant="secondary" size="sm" disabled={data.page * data.pageSize >= data.totalCount} onClick={() => setPage(page + 1)}>التالي</Button>
          </div>
        </div>
      </div>}
    </>}
  </div>
}

/** One supplier: totals, what was taken product by product with the prices paid, and the receipts themselves. */
export function AdminSupplierDetail({ token, digits, timezone, name }: Props & { name: string }) {
  const r = useRange(timezone, digits)
  const [selected, setSelected] = useState<Record<string, SupplierReceiptRow>>({})
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')
  const [errorDetails, setErrorDetails] = useState<string | undefined>()

  const filterKey = `${r.rangeFrom ?? ''}|${r.rangeTo ?? ''}|${name}`
  const [pageState, setPageState] = useState({ key: filterKey, page: 1 })
  const page = pageState.key === filterKey ? pageState.page : 1
  const setPage = (next: number) => setPageState({ key: filterKey, page: Math.max(1, next) })

  const state = useLoad<SupplierDetail | null>(
    () => (r.valid ? getSupplierDetail(token, name, { from: r.rangeFrom, to: r.rangeTo, page, pageSize: 25 }).catch((e: unknown) => {
      if ((e as { status?: number })?.status === 404) return null
      throw e
    }) : Promise.resolve(null)),
    [token, name, r.rangeFrom, r.rangeTo, page])

  const d = state.data
  const m = (v: number) => formatCurrency(v, digits)
  const n = (v: number) => formatDigits(new Intl.NumberFormat('en-US', { maximumFractionDigits: 2 }).format(v), digits)
  const receipts = useMemo(() => d?.receipts ?? [], [d])
  const picked = useMemo(() => Object.values(selected), [selected])
  const pickedTotal = sumMoney(picked.map((x) => x.totalCost))
  const allOnPage = receipts.length > 0 && receipts.every((x) => selected[x.id])
  const toggle = (row: SupplierReceiptRow) => setSelected((s) => { const next = { ...s }; if (next[row.id]) delete next[row.id]; else next[row.id] = row; return next })

  async function exportCsv() {
    if (!r.valid || !d) return
    setBusy(true); setError(''); setErrorDetails(undefined)
    try {
      const all: SupplierReceiptRow[] = []
      let pageNo = 1
      for (; pageNo <= 20; pageNo++) {
        const chunk = await getSupplierDetail(token, name, { from: r.rangeFrom, to: r.rangeTo, page: pageNo, pageSize: 100 })
        all.push(...chunk.receipts)
        if (all.length >= chunk.receiptCount || chunk.receipts.length === 0) break
      }
      const body: (string | number | null)[][] = all.map((x) => [
        when(x.receivedAt, timezone), x.invoiceReference ?? '', statusAr(x.status), x.receivedByName ?? '',
        x.lines.map((l) => `${l.productName} · ${l.quantity} × ${l.unitCost}`).join(' | '), toMoney2(x.totalCost),
      ])
      body.push(['الإجمالي', '', '', '', `${all.length} توريد`, toMoney2(sumMoney(all.map((x) => x.totalCost)))])
      downloadCsv(`ghost-supplier-${d.name}-${r.label}`, toCsv(['التاريخ', 'رقم الفاتورة', 'الحالة', 'الموظف', 'الأصناف', 'الإجمالي'], body))
    } catch (e) { setError(e instanceof Error ? e.message : 'تعذر تصدير الملف.'); setErrorDetails(rawErrorDetails(e)) }
    finally { setBusy(false) }
  }

  return <div className={`admin-page-content ${styles.screen}`}>
    <Link href="/admin/suppliers" className="admin-back-link no-print"><ArrowRight aria-hidden="true" />كل الموردين</Link>
    <PageHeader
      title={d?.name ?? 'المورد'}
      description="تقرير المورد: ما أخذناه منه، الكمية، أسعار الوحدة، يوم وتاريخ كل توريد، والإجماليات."
      actions={<>
        <button type="button" className="admin-secondary-button no-print" disabled={busy || !r.valid} onClick={() => void exportCsv()}><Download aria-hidden="true" />تصدير Excel (CSV)</button>
        <button type="button" className="admin-secondary-button no-print" onClick={() => window.print()}><Printer aria-hidden="true" />طباعة / PDF</button>
      </>}
    />
    {r.picker}
    <AdminSupplierPayments token={token} digits={digits} timezone={timezone} name={name} />
    {error && <p role="alert" className="admin-login-error">{error}<ErrorDetails text={errorDetails} /></p>}
    <Status loading={state.loading} error={state.error} />
    {!state.loading && !state.error && !d && <p>لا توجد توريدات مسجلة باسم هذا المورد.</p>}

    {d && <>
      <Grid columns={5} gap={3} className={styles.stats}>
        <Stat label="إجمالي المسحوب" value={m(d.totalCost)} hint={`${n(d.receiptCount)} توريد`} />
        <Stat label="الكمية المستلمة" value={n(d.unitCount)} hint={`${n(d.products.length)} منتج`} />
        <Stat label="بانتظار المراجعة" value={m(d.pendingCost)} hint={`${n(d.pendingCount)} توريد`} />
        <Stat label="مرفوض" value={m(d.rejectedCost)} hint={`${n(d.rejectedCount)} توريد`} />
        <Stat label="آخر توريد" mono={false} value={d.lastReceivedAt ? when(d.lastReceivedAt, timezone) : '—'} hint={d.firstReceivedAt ? `أول توريد ${when(d.firstReceivedAt, timezone)}` : undefined} />
      </Grid>

      <h2 className={styles.sectionTitle}>الأصناف وأسعار الشراء</h2>
      {d.products.length === 0 ? <p>لا توجد أصناف في هذه الفترة.</p> : <div className="admin-table-scroll"><table className={`admin-data-table ${styles.table}`}>
        <thead><tr><th scope="col">المنتج</th><th scope="col">الكمية</th><th scope="col">متوسط سعر الوحدة</th><th scope="col">أقل سعر</th><th scope="col">أعلى سعر</th><th scope="col">آخر سعر</th><th scope="col">آخر توريد</th><th scope="col">الإجمالي</th></tr></thead>
        <tbody>{d.products.map((p) => <tr key={p.productId} data-testid="supplier-product-row">
          <td><strong>{p.productName}</strong>{p.unit ? ` · ${p.unit}` : ''}</td>
          <td className="admin-mono">{n(p.quantity)}</td>
          <td className="admin-mono">{m(p.averageUnitCost)}</td>
          <td className="admin-mono">{m(p.minUnitCost)}</td>
          <td className="admin-mono">{m(p.maxUnitCost)}</td>
          <td className="admin-mono">{m(p.lastUnitCost)}</td>
          <td>{when(p.lastReceivedAt, timezone)}</td>
          <td className="admin-mono"><strong>{m(p.totalCost)}</strong></td>
        </tr>)}</tbody>
      </table></div>}

      <h2 className={styles.sectionTitle}>التوريدات</h2>
      {receipts.length === 0 ? <p>لا توجد توريدات في هذه الفترة.</p> : <>
        {picked.length > 0 && <div className={`panel ${styles.selection}`} role="status" data-testid="receipt-selection-total">
          <div className="panel-heading"><div><h2>تجميع المحدد</h2><p>{n(picked.length)} توريد مختار من هذه الصفحة</p></div><button type="button" className="admin-secondary-button" onClick={() => setSelected({})}><X aria-hidden="true" />مسح التحديد</button></div>
          <dl>
            <div><dt>عدد التوريدات</dt><dd className="admin-mono">{n(picked.length)}</dd></div>
            <div><dt>عدد الأصناف</dt><dd className="admin-mono">{n(picked.reduce((s, x) => s + x.lines.length, 0))}</dd></div>
            <div><dt>الكمية</dt><dd className="admin-mono">{n(picked.reduce((s, x) => s + x.lines.reduce((t, l) => t + l.quantity, 0), 0))}</dd></div>
            <div><dt>الإجمالي</dt><dd className="admin-mono" data-testid="receipt-selection-cost">{m(pickedTotal)}</dd></div>
          </dl>
        </div>}
        <div className="admin-table-scroll"><table className={`admin-data-table ${styles.table}`}>
          <thead><tr>
            <th scope="col" className={styles.check}><input type="checkbox" aria-label="تحديد كل التوريدات في الصفحة" checked={allOnPage} onChange={() => setSelected(allOnPage ? {} : Object.fromEntries(receipts.map((x) => [x.id, x])))} /></th>
            <th scope="col">التاريخ</th><th scope="col">الفاتورة</th><th scope="col">الموظف</th><th scope="col">الحالة</th><th scope="col">الأصناف</th><th scope="col">الإجمالي</th>
          </tr></thead>
          <tbody>{receipts.map((x) => <tr key={x.id} data-testid="supplier-receipt-row">
            <td className={styles.check}><input type="checkbox" aria-label={`تحديد توريد ${when(x.receivedAt, timezone)}`} checked={!!selected[x.id]} onChange={() => toggle(x)} /></td>
            <td>{when(x.receivedAt, timezone)}</td>
            <td className="admin-mono">{x.invoiceReference ?? '—'}</td>
            <td>{x.receivedByName ?? '—'}</td>
            <td><span className="admin-row-status">{statusAr(x.status)}</span></td>
            <td>{x.lines.map((l) => `${l.productName} · ${n(l.quantity)} × ${m(l.unitCost)}`).join('  |  ')}</td>
            <td className="admin-mono"><strong>{m(x.totalCost)}</strong></td>
          </tr>)}</tbody>
        </table></div>
        <div className="admin-table-pagination">
          <span>صفحة {n(d.page)} من {n(pageCount(d.receiptCount, d.pageSize, d.receipts.length))} · {n(d.receiptCount)} توريد</span>
          <div>
            <Button variant="secondary" size="sm" disabled={d.page <= 1} onClick={() => setPage(page - 1)}>السابق</Button>
            <Button variant="secondary" size="sm" disabled={d.page * d.pageSize >= d.receiptCount} onClick={() => setPage(page + 1)}>التالي</Button>
          </div>
        </div>
      </>}
    </>}
  </div>
}
