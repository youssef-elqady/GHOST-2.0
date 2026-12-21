'use client'

import { itemDescriptionLabel } from '@/lib/labels'
import { applyReceiptPageSize } from '@/lib/print-page'
import { getDebt, type DebtDetail } from '@/lib/api-debts'
import Link from 'next/link'
import { useEffect, useState } from 'react'
import { ArrowLeft } from 'lucide-react'
import { Drawer, DrawerMore } from '@/components/drawer'
import { Badge } from '@/components/ui/badge'
import { Button } from '@/components/ui/button'
import { Empty } from '@/components/ui/empty'
import { PageHeader } from '@/components/ui/page-header'
import { Status, useLoad, when } from '@/components/admin-common'
import { formatCurrency, formatDigits, zonedMidnight, zonedYmd, type DigitMode } from '@/lib/admin-format'
import { InvoiceSheet } from '@/components/invoice-sheet'
import { type ApiSaleGaming, getSale, getSaleMovieAmount, listSalesPage, listUsers, printInvoice, type ApiSale } from '@/lib/ghost-api'
import { pageCount } from '@/lib/pagination'
import styles from '@/components/admin-row-list.module.css'
import sales from '@/components/admin-sales.module.css'

const statusLabel = (s: string) => s === 'Paid' ? 'مدفوعة' : s === 'Refunded' ? 'مستردة' : s === 'Voided' ? 'ملغاة' : s === 'Draft' ? 'مسودة' : '—'
const PAGE = 50

/** Admin-only line: how much of the play charge was movie time. Shown only when there was some. */
function MovieAmountRow({ token, saleId, digits }: { token: string; saleId: string; digits: DigitMode }) {
  const [amount, setAmount] = useState(0)
  useEffect(() => { let live = true; getSaleMovieAmount(token, saleId).then((r) => { if (live) setAmount(r.amount) }).catch(() => { if (live) setAmount(0) }); return () => { live = false } }, [token, saleId])
  if (amount <= 0) return null
  return <div><dt>منها أفلام</dt><dd data-testid="sale-movie-amount">{formatCurrency(amount, digits)}</dd></div>
}
type Props = { token: string; digits: DigitMode; timezone: string }

/** Invoices list. The API returns every invoice for Admin; the page filters by status only. */
export function AdminSaleList({ token, digits, timezone }: Props) {
  const [selected, setSelected] = useState<ApiSale | null>(null)
  const [status, setStatus] = useState('')
  const [page, setPage] = useState(1)
  const [period, setPeriod] = useState('')
  const [typed, setTyped] = useState('')
  const [search, setSearch] = useState('')
  const range = () => {
    if (!period) return {}
    const t = zonedYmd(new Date(), timezone)
    const days = period === 'today' ? 0 : Number(period) - 1
    return { from: zonedMidnight(t.y, t.m, t.d - days, timezone).toISOString(), to: zonedMidnight(t.y, t.m, t.d + 1, timezone).toISOString() }
  }
  const state = useLoad<{ items: ApiSale[]; total: number }>(() => listSalesPage(token, { status: status || undefined, search: search || undefined, ...range(), page, pageSize: PAGE }), [token, status, page, period, search])
  const staff = useLoad<Record<string, string>>(async () => Object.fromEntries((await listUsers(token, { pageSize: 100 })).items.map((u) => [u.id, u.fullName])), [token])
  const items = state.data?.items ?? []
  const total = state.data?.total ?? 0
  const pages = pageCount(total, PAGE, items.length)
  return <div className={`admin-page-content ${styles.screen} ${sales.colsInvoice}`}>
    <PageHeader title="المبيعات والفواتير" description="ابحث عن فاتورة، راجع المدفوع والمرتجع، وافتح التفاصيل للطباعة." />
    <section className="ui-card ui-card--padded sales-filter-card" aria-label="البحث في الفواتير"><form className="admin-table-tools" onSubmit={(e) => { e.preventDefault(); setPage(1); setSearch(typed.trim()) }}>
      <label>رقم الفاتورة <input value={typed} onChange={(e) => setTyped(e.target.value)} placeholder="ابحث برقم الفاتورة" aria-label="بحث برقم الفاتورة" /></label>
      <button type="submit">بحث</button>
      <label>الفترة <select value={period} onChange={(e) => { setPage(1); setPeriod(e.target.value) }} aria-label="تصفية حسب الفترة"><option value="">كل الفترات</option><option value="today">اليوم</option><option value="7">آخر 7 أيام</option><option value="30">آخر 30 يوما</option></select></label>
    <label>الحالة <select value={status} onChange={(e) => { setPage(1); setStatus(e.target.value) }} aria-label="تصفية حسب الحالة"><option value="">الكل</option><option value="Paid">مدفوعة</option><option value="Refunded">مستردة</option></select></label>
    </form></section>
    <Status loading={state.loading} error={state.error} errorDetails={state.errorDetails} />
    {!state.loading && !state.error && items.length === 0 && <Empty title="لا توجد فواتير مطابقة" description="جرّب رقم فاتورة آخر أو غيّر الفترة والحالة. الفواتير الجديدة تظهر هنا بعد إتمام البيع." />}
    {items.length > 0 && <section aria-label="الفواتير" className={styles.list}>
      <div className={styles.head}><span>الفاتورة</span><span>الوقت</span><span>الكاشير</span><span>الحالة</span><span>الإجمالي</span><span /></div>
      {items.map((sale) => <article className={`calm-device-row ${styles.row}`} key={sale.id}>
        <strong className={styles.name} title={formatDigits(sale.invoiceNumber, digits)}><bdi>{formatDigits(sale.invoiceNumber, digits)}</bdi></strong>
        <span className={sales.muted} title={when(sale.createdAt, timezone)}>{when(sale.createdAt, timezone)}</span>
        <span className={sales.muted} title={(sale.createdById && staff.data?.[sale.createdById]) || '—'}>{(sale.createdById && staff.data?.[sale.createdById]) || '—'}</span>
        <span className={styles.statusCell}><Badge tone={sale.status === 'Paid' ? 'success' : sale.status === 'Refunded' || sale.status === 'Voided' ? 'danger' : 'warning'}>{statusLabel(sale.status)}</Badge></span>
        <span className={styles.num}>{formatCurrency(sale.total, digits)}</span>
        <span className={styles.action}><Button variant="secondary" size="sm" onClick={() => setSelected(sale)}>تفاصيل</Button></span>
      </article>)}
    </section>}
    {selected && <Drawer title={`فاتورة ${formatDigits(selected.invoiceNumber, digits)}`} onClose={() => setSelected(null)}>
      <dl className="calm-detail-list">
        <div><dt>الحالة</dt><dd>{statusLabel(selected.status)}</dd></div>
        <div><dt>الوقت</dt><dd>{when(selected.createdAt, timezone)}</dd></div>
        <div><dt>الكاشير</dt><dd>{(selected.createdById && staff.data?.[selected.createdById]) || '—'}</dd></div>
        <div><dt>الإجمالي</dt><dd>{formatCurrency(selected.total, digits)}</dd></div>
        <div><dt>المدفوع</dt><dd>{formatCurrency(selected.paidTotal, digits)}</dd></div>
        <MovieAmountRow token={token} saleId={selected.id} digits={digits} />
        {(selected.refundedAmount ?? 0) > 0 && <div><dt>المبلغ المسترد</dt><dd>{formatCurrency(selected.refundedAmount ?? 0, digits)}</dd></div>}
      </dl>
      <DrawerMore>
        <dl className="calm-detail-list"><div><dt>المجموع قبل الخصم</dt><dd>{formatCurrency(selected.subtotal, digits)}</dd></div><div><dt>الخصم</dt><dd>{formatCurrency(selected.discountAmount, digits)}</dd></div></dl>
        <h3>البنود</h3>
        <div className="record-table-wrap"><table className="record-table" aria-label="بنود الفاتورة">
          <thead><tr><th scope="col">الصنف</th><th scope="col">الكمية</th><th scope="col">سعر الوحدة</th><th scope="col">الإجمالي</th></tr></thead>
          <tbody>{selected.items.map((item, i) => <tr key={i}>
            <td>{itemDescriptionLabel(item.description)}</td>
            <td className="num">{formatDigits(item.quantity, digits)}</td>
            <td className="num">{formatCurrency(item.unitPrice, digits)}</td>
            <td className="num">{formatCurrency(item.lineTotal, digits)}</td>
          </tr>)}</tbody>
        </table></div>
        <Link prefetch={false} href={`/admin/sales/${selected.id}`}>سجل الفاتورة والطباعة</Link>
      </DrawerMore>
    </Drawer>}
    {total > PAGE && <nav className="admin-pager" aria-label="التنقل بين الصفحات">
      <button type="button" disabled={page <= 1} onClick={() => setPage(page - 1)}>السابق</button>
      <span>صفحة {formatDigits(String(page), digits)} من {formatDigits(String(pages), digits)} · {formatDigits(String(total), digits)} فاتورة</span>
      <button type="button" disabled={page >= pages} onClick={() => setPage(page + 1)}>التالي</button>
    </nav>}
  </div>
}

export function AdminSaleDetail({ token, digits, timezone, saleId }: Props & { saleId: string }) {
  const state = useLoad<ApiSale>(() => getSale(token, saleId), [token, saleId])
  // Only a sale that carries a debt has a debt record; asking for the others is a guaranteed 404.
  const hasDebt = (state.data?.debtAmount ?? 0) > 0
  const debt = useLoad<DebtDetail | null>(() => (hasDebt ? getDebt(token, saleId).catch(() => null) : Promise.resolve(null)), [token, saleId, hasDebt])
  const [printMsg, setPrintMsg] = useState('')
  const cashier = useLoad<string | null>(async () => {
    const id = state.data?.createdById
    if (!id) return null
    const users = await listUsers(token, { pageSize: 100 })
    return users.items.find((u) => u.id === id)?.fullName ?? null
  }, [token, state.data?.createdById])
  const [copy, setCopy] = useState(false)
  const [gaming, setGaming] = useState<ApiSaleGaming | null>(null)
  const [printErr, setPrintErr] = useState('')
  const s = state.data
  const [printing, setPrinting] = useState(false)
  async function print() {
    if (printing) return
    setPrinting(true)
    setPrintErr(''); setPrintMsg('')
    try { const r = await printInvoice(token, saleId); setPrintMsg(r.label); setCopy(r.isCopy); setGaming(r.gaming ?? null); document.body.classList.add('receipt-printing'); window.addEventListener('afterprint', () => { document.body.classList.remove('receipt-printing'); setPrinting(false) }, { once: true }); setTimeout(() => { const restorePageSize = applyReceiptPageSize(); window.addEventListener('afterprint', () => restorePageSize(), { once: true }); window.print() }, 50); setTimeout(() => setPrinting(false), 5000) }
    catch (e) { setPrintErr(e instanceof Error ? e.message : 'تعذر تسجيل الطباعة.'); setPrinting(false) }
  }
  return <div className="admin-page-content">
    <PageHeader title="تفاصيل الفاتورة" description="بنود الفاتورة والإجماليات." />
    <Link href="/admin/sales" className="admin-back-link"><ArrowLeft aria-hidden="true" />العودة إلى الفواتير</Link>
    <Status loading={state.loading} error={state.error} errorDetails={state.errorDetails} />
    {s && <>
      <dl>
        <div><dt>رقم الفاتورة</dt><dd className="admin-mono">{formatDigits(s.invoiceNumber, digits)}</dd></div>
        <div><dt>الحالة</dt><dd>{statusLabel(s.status)}</dd></div>
        <div><dt>الوقت</dt><dd>{when(s.createdAt, timezone)}</dd></div>
        {cashier.data && <div><dt>الكاشير</dt><dd>{cashier.data}</dd></div>}
        <div><dt>الشيفت</dt><dd><Link href={`/admin/shifts/${s.shiftId}`}>فتح الشيفت</Link></dd></div>
        {s.sessionId && <div><dt>الجلسة</dt><dd><Link href={`/admin/sessions/${s.sessionId}`}>فتح الجلسة</Link></dd></div>}
        <div><dt>المجموع قبل الخصم</dt><dd className="admin-mono">{formatCurrency(s.subtotal, digits)}</dd></div>
        <div><dt>الخصم</dt><dd className="admin-mono">{formatCurrency(s.discountAmount, digits)}</dd></div>
        <div><dt>الإجمالي</dt><dd className="admin-mono">{formatCurrency(s.total, digits)}</dd></div>
        <div><dt>المدفوع</dt><dd className="admin-mono">{formatCurrency(s.paidTotal, digits)}</dd></div>
        {(s.refundedAmount ?? 0) > 0 && <div><dt>المبلغ المسترد</dt><dd className="admin-mono">{formatCurrency(s.refundedAmount ?? 0, digits)}</dd></div>}
      </dl>
      <div className="admin-table-scroll"><table className="admin-data-table">
        <thead><tr><th scope="col">البند</th><th scope="col">الكمية</th><th scope="col">سعر الوحدة</th><th scope="col">الإجمالي</th></tr></thead>
        <tbody>{s.items.map((it, i) => <tr key={i}><td>{itemDescriptionLabel(it.description)}</td><td>{formatDigits(String(it.quantity), digits)}</td><td className="admin-mono">{formatCurrency(it.unitPrice, digits)}</td><td className="admin-mono">{formatCurrency(it.lineTotal, digits)}</td></tr>)}</tbody>
      </table></div>
      {debt.data && <div className="panel" data-testid="sale-debt">
        <div className="panel-heading"><div><h2>دين على عميل</h2><p>{debt.data.debt.customerName} · المتبقي {formatCurrency(debt.data.debt.remaining, digits)} من {formatCurrency(debt.data.debt.amount, digits)}</p></div><Link href="/admin/debts">سجل الديون</Link></div>
        {debt.data.payments.length === 0 ? <p>لا توجد سدادات بعد.</p> : <ul>{debt.data.payments.map((p) => <li key={p.id}>{when(p.createdAt, timezone)} · {formatCurrency(p.amount, digits)}</li>)}</ul>}
      </div>}
      <InvoiceSheet sale={s} isCopy={copy} gaming={gaming} />
      <button type="button" disabled={printing} onClick={() => void print()}>طباعة الفاتورة (تُسجَّل في التدقيق)</button>
      {printMsg && <p role="status">{printMsg}</p>}
      {printErr && <p role="alert" className="admin-login-error">{printErr}</p>}
    </>}
  </div>
}
