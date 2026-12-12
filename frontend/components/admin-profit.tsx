'use client'

import styles from '@/components/admin-profit.module.css'

import { useMemo, useState } from 'react'
import { Download, Printer, TrendingDown, TrendingUp } from 'lucide-react'
import { Alert } from '@/components/ui/alert'
import { PageHeader } from '@/components/ui/page-header'
import { DateField } from '@/components/date-field'
import { Status, useLoad } from '@/components/admin-common'
import { downloadCsv, toCsv } from '@/lib/csv'
import { sumMoney, toMoney2 } from '@/lib/money-sum'
import { percentText } from '@/lib/span'
import { formatCurrency, formatDigits, todayYmd, type DigitMode } from '@/lib/admin-format'
import { getMargins, getProfit, getProfitByActivity, type ActivityProfitRow, type MarginRow, type ProfitReport } from '@/lib/api-profit'

type Props = { token: string; digits: DigitMode; timezone: string }

const pad = (n: number) => String(n).padStart(2, '0')
// Venue days (Africa/Cairo), not the browser's: see admin-expenses for why.
const localDay = (d: Date, timezone: string) => todayYmd(timezone, d)
const daysAgo = (n: number) => { const d = new Date(); d.setDate(d.getDate() - n); return d }
const dayStart = (d: string) => new Date(`${d}T00:00:00`).toISOString()
const dayEnd = (d: string) => { const x = new Date(`${d}T00:00:00`); x.setDate(x.getDate() + 1); return x.toISOString() }
const monthStart = (timezone: string) => `${todayYmd(timezone).slice(0, 7)}-01`

const activityName = (a: string) => a === 'Single' ? 'ألعاب فردية' : a === 'Multi' ? 'ألعاب متعددة' : a === 'Movie' ? 'أفلام' : a === 'Products' ? 'منتجات' : a

function Stat({ label, value, hint, tone }: { label: string; value: string; hint?: string; tone?: 'good' | 'bad' }) {
  return <div className="admin-stat-card ui-card">
    <p>{label}</p>
    <strong className="admin-mono" style={tone ? { color: tone === 'good' ? 'var(--admin-green)' : 'var(--red-text, #b44b4b)' } : undefined}>{value}</strong>
    {hint && <p style={{ marginTop: 4 }}>{hint}</p>}
  </div>
}

/** Profit page: a real income statement from invoices, product cost and recorded expenses, plus margins per item. */
export function AdminProfit({ token, digits, timezone }: Props) {
  const [from, setFrom] = useState(() => localDay(daysAgo(29), timezone))
  const [to, setTo] = useState(() => todayYmd(timezone))
  const valid = !!from && !!to && to >= from

  const state = useLoad<{ profit: ProfitReport; margins: MarginRow[]; byActivity: ActivityProfitRow[] } | null>(async () => {
    if (!valid) return null
    const [profit, margins, byActivity] = await Promise.all([getProfit(token, dayStart(from), dayEnd(to)), getMargins(token, dayStart(from), dayEnd(to)), getProfitByActivity(token, dayStart(from), dayEnd(to))])
    return { profit, margins, byActivity }
  }, [token, from, to])

  const d = state.data
  const m = (v: number) => formatCurrency(v, digits)
  const n = (v: number) => formatDigits(new Intl.NumberFormat('en-US', { maximumFractionDigits: 2 }).format(v), digits)
  const s = d?.profit.statement
  const rows = useMemo(() => d?.margins ?? [], [d])

  const activityMonths = useMemo(() => {
    const map = new Map<string, ActivityProfitRow[]>()
    for (const r of d?.byActivity ?? []) map.set(r.month, [...(map.get(r.month) ?? []), r])
    return [...map.entries()].sort((a, b) => b[0].localeCompare(a[0]))
  }, [d])

  const byCategory = useMemo(() => {
    const map = new Map<string, { category: string; units: number; revenues: number[]; costs: number[]; profits: number[] }>()
    for (const r of rows) {
      const c = map.get(r.category) ?? { category: r.category || 'غير مصنف', units: 0, revenues: [], costs: [], profits: [] }
      c.units += r.units; c.revenues.push(r.revenue); c.costs.push(r.cost); c.profits.push(r.profit)
      map.set(r.category, c)
    }
    return [...map.values()].map((c) => {
      const revenue = sumMoney(c.revenues); const profit = sumMoney(c.profits)
      return { category: c.category, units: c.units, revenue, cost: sumMoney(c.costs), profit, margin: revenue === 0 ? 0 : Math.round((profit / revenue) * 10000) / 100 }
    }).sort((a, b) => b.profit - a.profit)
  }, [rows])

  // Anything selling under a 10% margin is flagged: the owner sees it without hunting through the table.
  const thin = useMemo(() => rows.filter((r) => r.revenue > 0 && r.marginPercent < 10).slice(0, 5), [rows])

  const best = useMemo(() => [...rows].sort((a, b) => b.marginPercent - a.marginPercent).slice(0, 5), [rows])
  const worst = useMemo(() => [...rows].sort((a, b) => a.marginPercent - b.marginPercent).slice(0, 5), [rows])

  function exportCsv() {
    if (!d || !s) return
    // Every monetary cell is written at exactly two decimals (toMoney2), the same shape the screen shows,
    // so the sheet the owner opens cannot read 60.599999999999994 or drop the .00 from a round number.
    const body: (string | number | null)[][] = [
      ['إيراد الفواتير', toMoney2(s.invoicesRevenue)], ['منه وقت اللعب', toMoney2(s.gamingRevenue)], ['منه منتجات', toMoney2(s.productRevenue)],
      ['مسحوبات الستاف (سعر الستاف)', toMoney2(s.staffRevenue)], ['تكلفة مسحوبات الستاف', toMoney2(-s.staffCost)],
      ['مرتجعات', toMoney2(-s.refunds)], ['صافي الإيراد', toMoney2(s.netRevenue)], ['التكلفة مسجلة؟', s.productCostKnown ? 'نعم' : 'لا'],
      ['تكلفة المنتجات المباعة', toMoney2(-s.productCost)], ['تكلفة بضاعة رجعت للمخزن', toMoney2(-s.returnedToStockCost)],
      ['مجمل الربح', toMoney2(s.grossProfit)],
      ['مصروفات التشغيل', toMoney2(-s.operatingExpenses)], ['صافي الربح', toMoney2(s.netProfit)], ['هامش صافي الربح %', s.netMarginPercent],
      ['الخصومات', toMoney2(s.discounts)],
      ['مسحوبات المالك (خارج قائمة الدخل)', toMoney2(s.withdrawals)], ['مشتريات مخزون نقدًا (خارج قائمة الدخل)', toMoney2(s.stockPurchases)],
      ['ديون على العملاء (خارج الإيراد، مش في الربح لحد ما تتحصل)', toMoney2(s.outstandingDebt)],
      ['', ''], ['المصروفات حسب البند', ''],
      ...d.profit.expensesByCategory.map((e) => [e.category, toMoney2(e.amount)] as (string | number)[]),
      ['', ''], ['الهامش حسب الفئة', ''],
      ...byCategory.map((c) => [`${c.category} (${c.units} وحدة)`, toMoney2(c.profit)] as (string | number)[]),
      ['', ''], ['المنتج', 'الكمية', 'الإيراد', 'التكلفة', 'الربح', 'الهامش %'],
      ...rows.map((r) => [r.name, r.units, toMoney2(r.revenue), toMoney2(r.cost), toMoney2(r.profit), r.marginPercent]),
    ]
    downloadCsv(`ghost-profit-${from}_${to}`, toCsv(['البند', 'القيمة'], body))
  }

  return <div className="admin-page-content">
    <PageHeader
      title="الأرباح"
      description="قائمة دخل من أرقام النظام نفسها: الإيراد ناقص تكلفة المنتجات المباعة وناقص المصروفات المسجلة = صافي الربح."
      actions={<>
        <button type="button" className="admin-secondary-button no-print" disabled={!d} onClick={exportCsv}><Download aria-hidden="true" />تصدير Excel (CSV)</button>
        <button type="button" className="admin-secondary-button no-print" onClick={() => window.print()}><Printer aria-hidden="true" />طباعة / PDF</button>
      </>}
    />
    <div className="admin-table-tools no-print">
      <DateField label="من" ariaLabel="من تاريخ" value={from} timezone={timezone} digits={digits} onChange={setFrom} />
      <DateField label="إلى" ariaLabel="إلى تاريخ" value={to} timezone={timezone} digits={digits} onChange={setTo} />
      <button type="button" className="admin-secondary-button" onClick={() => { setFrom(todayYmd(timezone)); setTo(todayYmd(timezone)) }}>اليوم</button>
      <button type="button" className="admin-secondary-button" onClick={() => { setFrom(localDay(daysAgo(6), timezone)); setTo(todayYmd(timezone)) }}>آخر 7 أيام</button>
      <button type="button" className="admin-secondary-button" onClick={() => { setFrom(monthStart(timezone)); setTo(todayYmd(timezone)) }}>هذا الشهر</button>
      <button type="button" className="admin-secondary-button" onClick={() => { setFrom(localDay(daysAgo(29), timezone)); setTo(todayYmd(timezone)) }}>آخر 30 يوم</button>
      {!valid && <span role="alert" className="admin-login-error">اختر فترة صحيحة.</span>}
    </div>
    <Status loading={state.loading} error={state.error} errorDetails={state.errorDetails} />

    {s && d && <>
      <div className="admin-stat-grid">
        <Stat label="صافي الإيراد" value={m(s.netRevenue)} hint={`فواتير ${m(s.grossRevenue)}${s.staffRevenue > 0 ? ` + ستاف ${m(s.staffRevenue)}` : ''} − مرتجعات ${m(s.refunds)}`} />
        <Stat label="تكلفة المنتجات المباعة" value={s.productCostKnown ? m(s.productCost) : 'مش مسجلة'} hint={s.productCostKnown ? 'بتكلفة مخزّنة وقت البيع' : 'مفيش تكلفة مسجلة للمنتجات المبيعة'} tone={s.productCostKnown ? undefined : 'bad'} />
        <Stat label="مجمل الربح" value={m(s.grossProfit)} hint={`هامش ${percentText(s.netRevenue === 0 ? 0 : (s.grossProfit / s.netRevenue) * 100)}`} tone={s.grossProfit >= 0 ? 'good' : 'bad'} />
        <Stat label="مصروفات التشغيل" value={m(s.operatingExpenses)} hint={`${n(d.profit.expensesByCategory.length)} بند`} />
        <Stat label="صافي الربح" value={m(s.netProfit)} hint={`هامش ${percentText(s.netMarginPercent)}`} tone={s.netProfit >= 0 ? 'good' : 'bad'} />
      </div>

      {thin.length > 0 && <Alert variant="warning" data-testid="thin-margins">
        <strong>منتجات هامشها أقل من ١٠٪: </strong>
        {thin.map((r) => `${r.name} (${percentText(r.marginPercent)})`).join(' · ')} — راجع سعر البيع أو سعر الشراء.
      </Alert>}

      {(d.profit.staffConsumptions?.length ?? 0) > 0 && <div className="admin-table-card ui-card" data-testid="profit-staff-consumption">
        <h2>مسحوبات الستاف</h2>
        <p className="subheading">اللي الموظفين خدوه بسعر الستاف: بند إيراد لوحده، وبتكلفته. مش فاتورة، وعشان كده مش في عدد الفواتير.</p>
        <div className="admin-table-scroll"><table className="admin-data-table" data-testid="profit-staff-table">
          <thead><tr><th scope="col">الموظف</th><th scope="col">الصنف</th><th scope="col">الكمية</th><th scope="col">بسعر الستاف</th><th scope="col">التكلفة</th></tr></thead>
          <tbody>{d.profit.staffConsumptions!.map((c) => <tr key={`${c.staffUserId}-${c.productId}`}>
            <td><strong>{c.staffName || 'موظف'}</strong></td><td>{c.productName}</td><td className="admin-mono">{n(c.quantity)}</td>
            <td className="admin-mono">{m(c.amount)}</td><td className="admin-mono">{m(c.cost)}</td>
          </tr>)}</tbody>
        </table></div>
      </div>}

      {!s.productCostKnown && (s.productRevenue + s.staffRevenue) > 0 && <Alert variant="warning" data-testid="profit-cost-unknown">
        <strong>التكلفة مش مسجلة: </strong>المنتجات اتباعت بـ{s.productRevenue + s.staffRevenue} ج.م ومفيش تكلفة شراء مسجلة للخامات، فالهامش اللي ظاهر مش حقيقي. سجّل توريد الخامات بتكلفتها وبعدها الأرقام دي تبقى صح.
      </Alert>}

      <div className="admin-table-card ui-card">
        <h2>قائمة الدخل</h2>
        <div className="admin-table-scroll"><table className="admin-data-table" data-testid="profit-statement">
          <thead><tr><th scope="col">البند</th><th scope="col">القيمة</th><th scope="col">من أين</th></tr></thead>
          <tbody>
            <tr><td>إيراد الفواتير</td><td className="admin-mono" data-testid="profit-invoices">{m(s.invoicesRevenue)}</td><td>فواتير مدفوعة في الفترة، بعد الخصم</td></tr>
            <tr><td>وقت اللعب</td><td className="admin-mono" data-testid="profit-gaming">{m(s.gamingRevenue)}</td><td>جلسات ألعاب اتفوترت في الفترة، قبل الخصم</td></tr>
            <tr><td>منتجات</td><td className="admin-mono" data-testid="profit-products">{m(s.productRevenue)}</td><td>منتجات على الفواتير، قبل الخصم</td></tr>
            {s.staffRevenue > 0 && <tr><td>مسحوبات الستاف (سعر الستاف)</td><td className="admin-mono" data-testid="profit-staff">{m(s.staffRevenue)}</td><td>اللي الموظفين خدوه، بتكلفة {m(s.staffCost)}</td></tr>}
            {s.discounts > 0 && <tr><td>خصومات</td><td className="admin-mono" data-testid="profit-discounts">{m(-s.discounts)}</td><td>خصومات على فواتير الفترة، الفرق بين إيراد الفواتير وسطوره</td></tr>}
            <tr><td>مرتجعات</td><td className="admin-mono">{m(-s.refunds)}</td><td>مرتجعات مسجلة في الفترة</td></tr>
            <tr><td><strong>صافي الإيراد</strong></td><td className="admin-mono"><strong>{m(s.netRevenue)}</strong></td><td>إيراد الفواتير{ s.staffRevenue > 0 ? ' + الستاف' : '' } − المرتجعات</td></tr>
            <tr><td>تكلفة المنتجات المباعة</td><td className="admin-mono">{s.productCostKnown ? m(-s.productCost) : 'مش مسجلة'}</td><td>{s.productCostKnown ? 'تكلفة الوحدة المحفوظة على بند البيع' : 'مفيش توريد مسجل بتكلفة، فالتكلفة صفر مش حقيقية'}</td></tr>
            {s.returnedToStockCost > 0 && <tr><td>تكلفة بضاعة رجعت للمخزن</td><td className="admin-mono" data-testid="profit-returned-cost">{m(-s.returnedToStockCost)}</td><td>مرتجعات رجّعت البضاعة للمخزن: تكلفتها خرجت من التكلفة</td></tr>}
            <tr><td><strong>مجمل الربح</strong></td><td className="admin-mono"><strong>{m(s.grossProfit)}</strong></td><td>صافي الإيراد − التكلفة{ s.returnedToStockCost > 0 ? ' + تكلفة البضاعة اللي رجعت' : '' }</td></tr>
            <tr><td>مصروفات تشغيل</td><td className="admin-mono">{m(-s.operatingExpenses)}</td><td>مصروفات مسجلة على الشيفتات</td></tr>
            <tr><td><strong>صافي الربح</strong></td><td className="admin-mono"><strong data-testid="profit-net">{m(s.netProfit)}</strong></td><td>مجمل الربح − المصروفات</td></tr>
            <tr><td>هامش صافي الربح</td><td className="admin-mono">{percentText(s.netMarginPercent)}</td><td>صافي الربح ÷ صافي الإيراد</td></tr>
          </tbody>
        </table>
        <div data-testid="profit-debt" className={styles.debtNote}>
          ديون على العملاء: <strong className="admin-mono">{m(s.outstandingDebt)}</strong> — خارج الإيراد، ومش محسوبة في الربح لحد ما تتحصل.
        </div></div>
        <p className="subheading">إيراد الألعاب {m(s.gamingRevenue)} · إيراد المنتجات {m(s.productRevenue)} · الخصومات {m(s.discounts)}. المسحوبات ({m(s.withdrawals)}) ومشتريات المخزون نقدًا ({m(s.stockPurchases)}) معروضة للمعلومة فقط: ليست مصروفًا يخصم من الربح.</p>
      </div>

      <details className="admin-table-card ui-card" data-testid="profit-by-activity" open>
        <summary className={styles.toggle}><h2 className={styles.toggleTitle}>الربح حسب النشاط، شهر بشهر</h2></summary>
        <p className="subheading">إيراد كل نشاط وتكلفته المباشرة وهامشه. الألعاب بتتقسم حسب النوع من وقت الجلسة المحاسب عليها، ومجموعها يساوي إيراد الألعاب بالظبط. تخصيص الكهرباء والإنترنت على الأنشطة لسه مش متبني.</p>
        {activityMonths.length === 0 ? <p>لا توجد مبيعات في هذه الفترة.</p> : activityMonths.map(([month, list]) => (
          <div key={month}>
            <h3 className={`subheading ${styles.monthHeading}`}>شهر {month}</h3>
            <div className="admin-table-scroll"><table className="admin-data-table">
              <thead><tr><th scope="col">النشاط</th><th scope="col">الإيراد</th><th scope="col">التكلفة المباشرة</th><th scope="col">الربح</th><th scope="col">الهامش</th></tr></thead>
              <tbody>{list.map((r) => <tr key={r.activity}>
                <td><strong>{activityName(r.activity)}</strong></td><td className="admin-mono">{m(r.revenue)}</td>
                <td className="admin-mono">{m(r.directCost)}</td><td className="admin-mono">{m(r.grossProfit)}</td>
                <td className="admin-mono">{percentText(r.marginPercent)}</td>
              </tr>)}</tbody>
            </table></div>
          </div>
        ))}
      </details>

      <h2>المصروفات حسب البند</h2>
      {d.profit.expensesByCategory.length === 0
        ? <p>لا توجد مصروفات مسجلة في هذه الفترة.</p>
        : <div className="admin-table-scroll"><table className="admin-data-table" data-testid="expense-categories">
          <thead><tr><th scope="col">البند</th><th scope="col">عدد الحركات</th><th scope="col">المبلغ</th><th scope="col">النسبة من المصروفات</th></tr></thead>
          <tbody>{d.profit.expensesByCategory.map((e) => <tr key={e.category}>
            <td>{e.category}</td><td className="admin-mono">{n(e.count)}</td><td className="admin-mono">{m(e.amount)}</td>
            <td className="admin-mono">{percentText(s.operatingExpenses === 0 ? 0 : (e.amount / s.operatingExpenses) * 100)}</td>
          </tr>)}</tbody>
        </table></div>}

      {d.profit.spread && d.profit.spread.categories.length > 0 && <details className="ov-more" data-testid="expense-spread">
        <summary>توزيع الفواتير على شهورها (تقريبي)</summary>
        <p className="modal-note">فواتير بتغطي أكتر من شهر (زي الكهرباء والنت) متقسمة على شهورها عشان تشوف تكلفة الشهر تقريبًا. الأرقام دي للاطّلاع بس: لا بتغيّر فاتورة ولا سعر ولا نقدية.</p>
        <div className="admin-table-scroll"><table className="admin-data-table">
          <thead><tr><th scope="col">البند</th><th scope="col">إجمالي الفواتير</th><th scope="col">الشهور</th><th scope="col">شهريًا تقريبي</th></tr></thead>
          <tbody>{d.profit.spread.categories.map((c) => <tr key={c.category}>
            <td>{c.category}</td><td className="admin-mono">{m(c.totalAmount)}</td><td className="admin-mono">{n(c.months)}</td><td className="admin-mono">{m(c.perMonth)}</td>
          </tr>)}</tbody>
        </table></div>
        <p className="modal-note">حصة هذه الفترة من الفواتير الموزعة: <strong className="admin-mono">{m(d.profit.spread.allocatedForPeriod)}</strong> — صافي الفترة بعد التوزيع (تقريبي): <strong className="admin-mono">{m(d.profit.spread.adjustedNetApprox)}</strong></p>
      </details>}

      <h2>الهامش حسب الفئة</h2>
      {byCategory.length === 0 ? <p>لا توجد مبيعات منتجات في هذه الفترة.</p> : <div className="admin-table-scroll"><table className="admin-data-table" data-testid="category-margins">
        <thead><tr><th scope="col">الفئة</th><th scope="col">الوحدات</th><th scope="col">الإيراد</th><th scope="col">التكلفة</th><th scope="col">الربح</th><th scope="col">الهامش</th></tr></thead>
        <tbody>{byCategory.map((c) => <tr key={c.category}>
          <td><strong>{c.category}</strong></td><td className="admin-mono">{n(c.units)}</td><td className="admin-mono">{m(c.revenue)}</td>
          <td className="admin-mono">{m(c.cost)}</td><td className="admin-mono">{m(c.profit)}</td><td className="admin-mono">{n(c.margin)}%</td>
        </tr>)}</tbody>
      </table></div>}

      <div className={styles.cards}>
        <div className={`admin-table-card ui-card ${styles.noTop}`}>
          <h2><TrendingUp aria-hidden="true" size={16} /> أعلى ٥ هوامش</h2>
          {best.length === 0 ? <p className={styles.empty}>لا توجد بيانات.</p> : <div className={styles.marginList}>{best.map((r) => <div key={r.productId} className={styles.row}><span className={styles.name}>{r.name}</span><span className={styles.value}>{percentText(r.marginPercent)} · {m(r.profit)}{r.cost === 0 && <em> · بدون تكلفة مسجلة</em>}</span></div>)}</div>}
        </div>
        <div className={`admin-table-card ui-card ${styles.noTop}`}>
          <h2><TrendingDown aria-hidden="true" size={16} /> أقل ٥ هوامش</h2>
          {worst.length > 0 && worst.every((r) => r.cost === 0) && <p className={styles.empty} data-testid="no-cost-note">منتجات بلا تكلفة شراء مسجلة هامشها 100٪ دائمًا. سجّل التوريد بتكلفته ليظهر الترتيب الحقيقي.</p>}
          {worst.length === 0 ? <p className={styles.empty}>لا توجد بيانات.</p> : <div className={styles.marginList}>{worst.map((r) => <div key={r.productId} className={styles.row}><span className={styles.name}>{r.name}</span><span className={styles.value}>{percentText(r.marginPercent)} · {m(r.profit)}{r.cost === 0 && <em> · بدون تكلفة مسجلة</em>}</span></div>)}</div>}
        </div>
      </div>

      <h2>ربح كل منتج</h2>
      {rows.length === 0 ? <p>لا توجد مبيعات منتجات في هذه الفترة.</p> : <div className="admin-table-scroll"><table className="admin-data-table" data-testid="product-margins">
        <thead><tr><th scope="col">المنتج</th><th scope="col">الفئة</th><th scope="col">الوحدات</th><th scope="col">الإيراد</th><th scope="col">التكلفة</th><th scope="col">الربح</th><th scope="col">الهامش</th></tr></thead>
        <tbody>{rows.map((r) => <tr key={r.productId}>
          <td><strong>{r.name}</strong></td><td>{r.category}</td><td className="admin-mono">{n(r.units)}{(r.staffUnits ?? 0) > 0 ? <small data-testid={`staff-units-${r.productId}`}> (منها {n(r.staffUnits ?? 0)} ستاف)</small> : null}</td>
          <td className="admin-mono">{m(r.revenue)}</td><td className="admin-mono">{m(r.cost)}</td><td className="admin-mono">{m(r.profit)}</td><td className="admin-mono">{percentText(r.marginPercent)}</td>
        </tr>)}</tbody>
      </table></div>}
      <div className={styles.hero} data-testid="profit-net-hero">
        <span className={styles.heroLabel}>{`صافي الربح للفترة ${from || ''}${from || to ? ' ← ' : ''}${to || ''}`}</span>
        <strong className={styles.heroValue}>{m(s.netProfit)}</strong>
      </div>
      <p className="subheading">الهامش محسوب على الفواتير غير المرتجعة، وبتكلفة الوحدة المحفوظة وقت البيع، فلا يتغير رقم قديم إذا تغيرت تكلفة الشراء اليوم.</p>
    </>}
  </div>
}
