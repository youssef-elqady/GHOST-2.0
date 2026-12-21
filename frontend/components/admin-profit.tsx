'use client'

import styles from '@/components/admin-profit.module.css'

import { useMemo } from 'react'
import Link from 'next/link'
import { Download, Printer, TrendingDown, TrendingUp } from 'lucide-react'
import { Alert } from '@/components/ui/alert'
import { PageHeader } from '@/components/ui/page-header'
import { Status, useLoad } from '@/components/admin-common'
import { useRange } from '@/components/use-period'
import { downloadCsv, toCsv } from '@/lib/csv'
import { sumMoney, toMoney2 } from '@/lib/money-sum'
import { percentText } from '@/lib/span'
import { formatCurrency, formatDate, formatDigits, type DigitMode } from '@/lib/admin-format'
import { activityLines, settleStatement, type ActivityLine } from '@/lib/profit-blocks'
import { getMargins, getProfit, getProfitByActivity, type ActivityProfitRow, type MarginRow, type ProfitReport } from '@/lib/api-profit'

type Props = { token: string; digits: DigitMode; timezone: string }

const activityName = (a: string) => a === 'Single' ? 'ألعاب فردية' : a === 'Multi' ? 'ألعاب متعددة' : a === 'Movie' ? 'أفلام' : a === 'Products' ? 'منتجات' : a

/**
 * The profit page (owner, 8 Dec 2026: "مش عاجباني حاسسها تتوه صاحب المكان"). It opens on today, and reads top to bottom as
 * one line per activity - play time, drinks, products - then the period's expenses, then one net profit line. The detail
 * that used to be four stacked tables (per product, per category, month by month, staff takes) is still here, below the
 * figures and behind its own heading, so nothing is lost and nothing has to be read before the answer.
 */
export function AdminProfit({ token, digits, timezone }: Props) {
  const r = useRange(timezone, digits)

  const state = useLoad<{ profit: ProfitReport; margins: MarginRow[]; byActivity: ActivityProfitRow[] } | null>(async () => {
    if (!r.valid) return null
    const [profit, margins, byActivity] = await Promise.all([
      getProfit(token, r.rangeFrom, r.rangeTo),
      getMargins(token, r.rangeFrom, r.rangeTo),
      getProfitByActivity(token, r.rangeFrom, r.rangeTo),
    ])
    return { profit, margins, byActivity }
  }, [token, r.rangeFrom, r.rangeTo])

  const d = state.data
  const m = (v: number) => formatCurrency(v, digits)
  const periodLabel = r.from === r.to ? formatDate(r.from, timezone, digits) : `${formatDate(r.from, timezone, digits)} ← ${formatDate(r.to, timezone, digits)}`
  const n = (v: number) => formatDigits(new Intl.NumberFormat('en-US', { maximumFractionDigits: 2 }).format(v), digits)
  const s = d?.profit.statement
  const rows = useMemo(() => d?.margins ?? [], [d])

  // The activity lines are the server's own, read off the profit report; nothing here adds two reports together.
  const lines = useMemo<ActivityLine[]>(() => (d ? activityLines(d.profit) : []), [d])
  const settle = useMemo(() => (s ? settleStatement(lines, {
    discount: s.discounts,
    refunds: s.refunds,
    returnedToStockCost: s.returnedToStockCost,
    expenses: s.operatingExpenses,
    serverGrossProfit: s.grossProfit,
    serverNetProfit: s.netProfit,
  }) : null), [lines, s])

  const activityMonths = useMemo(() => {
    const map = new Map<string, ActivityProfitRow[]>()
    for (const row of d?.byActivity ?? []) map.set(row.month, [...(map.get(row.month) ?? []), row])
    return [...map.entries()].sort((a, b) => b[0].localeCompare(a[0]))
  }, [d])

  const byCategory = useMemo(() => {
    const map = new Map<string, { category: string; units: number; revenues: number[]; costs: number[]; profits: number[] }>()
    for (const row of rows) {
      const c = map.get(row.category) ?? { category: row.category || 'غير مصنف', units: 0, revenues: [], costs: [], profits: [] }
      c.units += row.units; c.revenues.push(row.revenue); c.costs.push(row.cost); c.profits.push(row.profit)
      map.set(row.category, c)
    }
    return [...map.values()].map((c) => {
      const revenue = sumMoney(c.revenues); const profit = sumMoney(c.profits)
      return { category: c.category, units: c.units, revenue, cost: sumMoney(c.costs), profit, margin: revenue === 0 ? 0 : Math.round((profit / revenue) * 10000) / 100 }
    }).sort((a, b) => b.profit - a.profit)
  }, [rows])

  // Anything selling under a 10% margin is flagged: the owner sees it without hunting through the table.
  const thin = useMemo(() => rows.filter((row) => row.revenue > 0 && row.marginPercent < 10).slice(0, 5), [rows])
  const best = useMemo(() => [...rows].sort((a, b) => b.marginPercent - a.marginPercent).slice(0, 5), [rows])
  const worst = useMemo(() => [...rows].sort((a, b) => a.marginPercent - b.marginPercent).slice(0, 5), [rows])

  function exportCsv() {
    if (!d || !s || !settle) return
    // Every monetary cell is written at exactly two decimals (toMoney2), the same shape the screen shows, so the sheet the
    // owner opens cannot read 60.599999999999994 or drop the .00 from a round number.
    const body: (string | number | null)[][] = [
      ['النشاط', 'الإيراد', 'التكلفة', 'الربح', 'الهامش %'],
      ...lines.map((line) => [line.label, toMoney2(line.totals.revenue), toMoney2(line.totals.cost), toMoney2(line.totals.profit), line.marginPercent === null ? '' : line.marginPercent] as (string | number)[]),
      ['مجمل الأنشطة', toMoney2(settle.activityProfit), '', '', ''],
      ['خصومات', '', '', toMoney2(-settle.discount), ''],
      ['مرتجعات', '', '', toMoney2(-settle.refunds), ''],
      ['تكلفة بضاعة رجعت للمخزن', '', '', toMoney2(settle.returnedToStockCost), ''],
      ['مجمل الربح', '', '', toMoney2(settle.grossProfit), ''],
      ['المصروفات', '', '', toMoney2(settle.expenses), ''],
      ['صافي الربح', '', '', toMoney2(settle.netProfit), ''],
      ['هامش صافي الربح %', s.netMarginPercent, '', '', ''],
      ['', '', '', '', ''],
      ['منتجات من غير تكلفة مسجلة؟', s.productCostKnown ? 'لا' : 'نعم', '', '', ''],
      ['مسحوبات المالك (خارج قائمة الدخل)', toMoney2(s.withdrawals), '', '', ''],
      ['مشتريات مخزون نقدًا (خارج قائمة الدخل)', toMoney2(s.stockPurchases), '', '', ''],
      ['ديون على العملاء (خارج الإيراد، مش في الربح لحد ما تتحصل)', toMoney2(s.outstandingDebt), '', '', ''],
      ['', '', '', '', ''],
      ['المصروفات حسب البند', 'المبلغ', '', '', ''],
      ...d.profit.expensesByCategory.map((e) => [e.category, toMoney2(e.amount), '', '', ''] as (string | number)[]),
      ['', '', '', '', ''],
      ['المنتج', 'الكمية', 'الإيراد', 'التكلفة', 'الربح', 'الهامش %'],
      ...rows.map((row) => [row.name, row.units, toMoney2(row.revenue), toMoney2(row.cost), toMoney2(row.profit), row.marginPercent]),
    ]
    downloadCsv(`ghost-profit-${r.label}`, toCsv(['البند', 'القيمة'], body))
  }

  return <div className="admin-page-content">
    <PageHeader
      title="الأرباح"
      description="إيراد الفترة ناقص تكلفة البضاعة اللي اتباعت وناقص المصروفات = صافي الربح."
      actions={<>
        <button type="button" className="admin-secondary-button no-print" disabled={!d} onClick={exportCsv}><Download aria-hidden="true" />تصدير Excel (CSV)</button>
        <button type="button" className="admin-secondary-button no-print" onClick={() => window.print()}><Printer aria-hidden="true" />طباعة / PDF</button>
      </>}
    />
    {r.picker}
    <Status loading={state.loading} error={state.error} errorDetails={state.errorDetails} />

    {s && d && settle && <>
      {!settle.reconciles && <Alert variant="warning" data-testid="profit-does-not-reconcile">
        <strong>الأرقام مش مظبوطة: </strong>سطور الأنشطة مش موصّلة لصافي الربح اللي حسابه السيرفر. متعتمدش على الصفحة دي لحد ما تتراجع.
      </Alert>}

      {!s.productCostKnown && (s.productRevenue + s.staffRevenue) > 0 && <Alert variant="warning" data-testid="profit-cost-unknown">
        <strong>التكلفة مش مسجلة: </strong>المنتجات اتباعت بـ{m(s.productRevenue + s.staffRevenue)} ج.م ومفيش تكلفة شراء مسجلة للخامات، فالهامش اللي ظاهر مش حقيقي. سجّل توريد الخامات بتكلفتها وبعدها الأرقام دي تبقى صح.
      </Alert>}

      <section className={`admin-table-card ui-card ${styles.statement}`} data-testid="profit-activities">
        <div className="admin-table-scroll"><table className="admin-data-table" data-testid="profit-statement">
          <thead><tr>
            <th scope="col">النشاط</th><th scope="col">الإيراد</th><th scope="col">التكلفة</th><th scope="col">الربح</th><th scope="col">الهامش</th><th scope="col"><span className={styles.srOnly}>التفاصيل</span></th>
          </tr></thead>
          <tbody>
            {lines.length === 0 && <tr><td colSpan={6}>مفيش مبيعات في الفترة دي.</td></tr>}
            {lines.map((line) => <tr key={line.key} data-testid={`profit-line-${line.key}`}>
              <td><strong>{line.label}</strong></td>
              <td className="admin-mono" data-testid={`profit-${line.key}-revenue`}>{m(line.totals.revenue)}</td>
              <td className="admin-mono">{line.key === 'gaming' ? '—' : m(line.totals.cost)}</td>
              <td className="admin-mono">{m(line.totals.profit)}</td>
              <td className="admin-mono">{line.marginPercent === null ? '—' : percentText(line.marginPercent)}</td>
              <td className={styles.open}><Link href={line.href} aria-label={`تفاصيل ${line.label}`} data-testid={`profit-${line.key}-open`}>←</Link></td>
            </tr>)}

            {settle.discount > 0 && <tr data-testid="profit-line-discounts" className={styles.adjust}>
              <td>خصومات</td><td /><td /><td className="admin-mono">{m(-settle.discount)}</td><td /><td />
            </tr>}
            {settle.refunds > 0 && <tr data-testid="profit-line-refunds" className={styles.adjust}>
              <td>مرتجعات</td><td /><td /><td className="admin-mono">{m(-settle.refunds)}</td><td /><td />
            </tr>}
            {settle.returnedToStockCost > 0 && <tr data-testid="profit-line-returned" className={styles.adjust}>
              <td>تكلفة بضاعة رجعت للمخزن</td><td /><td /><td className="admin-mono">{m(settle.returnedToStockCost)}</td><td /><td />
            </tr>}

            <tr className={styles.subtotal} data-testid="profit-gross">
              <td>مجمل الربح</td>
              <td className="admin-mono">{m(settle.revenue)}</td>
              <td className="admin-mono">{m(settle.cost)}</td>
              {/* A total the server cannot reach is not printed: the safety net stays in the arithmetic, the screen just
                  does not show a number it could not stand behind. */}
              <td className="admin-mono">{settle.reconciles ? m(settle.grossProfit) : '—'}</td>
              <td /><td />
            </tr>

            <tr data-testid="profit-line-expenses">
              <td>المصروفات</td><td /><td />
              {/* No minus sign (owner, 15 Dec 2026): the row is already labelled المصروفات, so "-7" reads as a double
                  negative next to the net line that does the subtraction. */}
              <td className="admin-mono">{m(settle.expenses)}</td><td />
              <td className={styles.open}><Link href="/admin/expenses" aria-label="تفاصيل المصروفات" data-testid="profit-expenses-open">←</Link></td>
            </tr>
          </tbody>
        </table></div>
        <p className="subheading">الهامش هنا على تكلفة البضاعة بس: الإيجار والكهرباء والمرتبات في سطر المصروفات تحت.</p>
      </section>

      <div className={styles.hero} data-testid="profit-net-hero">
        <span className={styles.heroLabel}>صافي الربح · {periodLabel}</span>
        <strong className={`${styles.heroValue} admin-mono`} data-testid="profit-net">{settle.reconciles ? m(settle.netProfit) : '—'}</strong>
        <Link className={styles.heroArrow} href="/admin/reports" aria-label="تفاصيل صافي الربح">←</Link>
      </div>

      {/* Not "cash stock purchases": this is only what left the drawer. A purchase paid from the treasury after hours, or
          one taken on credit, is not in it, and the label has to say so rather than let the owner read it as the total. */}
      <p className={styles.note}>المسحوبات ({m(s.withdrawals)}) ومشتريات اتدفعت من الدرج ({m(s.stockPurchases)}) معروضة للمعلومة: مش مصروف يخصم من الربح. الرقم ده اللي خرج من الدرج بس — مش داخل فيه المدفوع من الخزينة بعد ساعات العمل ولا المشتريات الآجلة.</p>
      <p className={styles.debtNote} data-testid="profit-debt">ديون على العملاء: <strong className="admin-mono">{m(s.outstandingDebt)}</strong> — خارج الإيراد، ومش محسوبة في الربح لحد ما تتحصل.</p>

      {thin.length > 0 && <Alert variant="warning" data-testid="thin-margins">
        <strong>منتجات هامشها أقل من ١٠٪: </strong>
        {thin.map((row) => `${row.name} (${percentText(row.marginPercent)})`).join(' · ')} — راجع سعر البيع أو سعر الشراء.
      </Alert>}

      <section className={`admin-table-card ui-card ${styles.details}`} data-testid="profit-products">
        <h2>اللي اتباع، صنف صنف</h2>
        <p className="subheading">الإيراد والتكلفة والربح لكل فئة ولكل منتج في الفترة. سطور الأنشطة فوق هي مجموع الجدولين دول قبل الخصم والمرتجعات — الاتنين بيتخصموا بعد السطور، عشان كده مجمل الربح ممكن يكون أقل من مجموع الجدولين.</p>
        <h3>الهامش حسب الفئة</h3>
        {byCategory.length === 0 ? <p>لا توجد مبيعات منتجات في هذه الفترة.</p> : <div className="admin-table-scroll"><table className="admin-data-table" data-testid="category-margins">
          <thead><tr><th scope="col">الفئة</th><th scope="col">الوحدات</th><th scope="col">الإيراد</th><th scope="col">التكلفة</th><th scope="col">الربح</th><th scope="col">الهامش</th></tr></thead>
          <tbody>{byCategory.map((c) => <tr key={c.category}>
            <td><strong>{c.category}</strong></td><td className="admin-mono">{n(c.units)}</td><td className="admin-mono">{m(c.revenue)}</td>
            <td className="admin-mono">{m(c.cost)}</td><td className="admin-mono">{m(c.profit)}</td><td className="admin-mono">{c.margin > 0 ? percentText(c.margin) : '—'}</td>
          </tr>)}</tbody>
        </table></div>}

        <h3>ربح كل منتج</h3>
        {rows.length === 0 ? <p>لا توجد مبيعات منتجات في هذه الفترة.</p> : <div className="admin-table-scroll"><table className="admin-data-table" data-testid="product-margins">
          <thead><tr><th scope="col">المنتج</th><th scope="col">الفئة</th><th scope="col">الوحدات</th><th scope="col">الإيراد</th><th scope="col">التكلفة</th><th scope="col">الربح</th><th scope="col">الهامش</th></tr></thead>
          <tbody>{rows.map((row) => <tr key={row.productId}>
            <td><strong>{row.name}</strong></td><td>{row.category}</td><td className="admin-mono">{n(row.units)}{(row.staffUnits ?? 0) > 0 ? <small data-testid={`staff-units-${row.productId}`}> (منها {n(row.staffUnits ?? 0)} ستاف)</small> : null}</td>
            <td className="admin-mono">{m(row.revenue)}</td><td className="admin-mono">{m(row.cost)}</td><td className="admin-mono">{m(row.profit)}</td>
            <td className="admin-mono">{row.marginPercent > 0 ? percentText(row.marginPercent) : '—'}</td>
          </tr>)}</tbody>
        </table></div>}

      </section>

      <details className={`admin-table-card ui-card ${styles.details}`} data-testid="profit-details">
        <summary className={styles.toggle}><h2 className={styles.toggleTitle}>التفاصيل</h2></summary>
        <p className="subheading">كل اللي تحت السطور اللي فوق: كل منتج لوحده، والفئة، والشهر، ومسحوبات الستاف.</p>

        <h3>المصروفات حسب البند</h3>
        {d.profit.expensesByCategory.length === 0
          ? <p>لا توجد مصروفات مسجلة في هذه الفترة.</p>
          : <div className="admin-table-scroll"><table className="admin-data-table" data-testid="expense-categories">
            <thead><tr><th scope="col">البند</th><th scope="col">عدد الحركات</th><th scope="col">المبلغ</th><th scope="col">النسبة من المصروفات</th></tr></thead>
            <tbody>{d.profit.expensesByCategory.map((e) => <tr key={e.category}>
              <td>{e.category}</td><td className="admin-mono">{n(e.count)}</td><td className="admin-mono">{m(e.amount)}</td>
              <td className="admin-mono">{percentText(s.operatingExpenses === 0 ? 0 : (e.amount / s.operatingExpenses) * 100)}</td>
            </tr>)}</tbody>
          </table></div>}

        <h3>الربح حسب النشاط، شهر بشهر</h3>
        <p className="subheading">إيراد كل نشاط وتكلفته المباشرة وهامشه. الألعاب بتتقسم حسب النوع من وقت الجلسة المحاسب عليها، ومجموعها يساوي إيراد الألعاب بالظبط. تخصيص الكهرباء والإنترنت على الأنشطة لسه مش متبني.</p>
        <div data-testid="profit-by-activity">
          {activityMonths.length === 0 ? <p>لا توجد مبيعات في هذه الفترة.</p> : activityMonths.map(([month, list]) => (
            <div key={month}>
              <h4 className={`subheading ${styles.monthHeading}`}>شهر {month}</h4>
              <div className="admin-table-scroll"><table className="admin-data-table">
                <thead><tr><th scope="col">النشاط</th><th scope="col">الإيراد</th><th scope="col">التكلفة المباشرة</th><th scope="col">الربح</th><th scope="col">الهامش</th></tr></thead>
                <tbody>{list.map((row) => <tr key={row.activity}>
                  <td><strong>{activityName(row.activity)}</strong></td><td className="admin-mono">{m(row.revenue)}</td>
                  <td className="admin-mono">{m(row.directCost)}</td><td className="admin-mono">{m(row.grossProfit)}</td>
                  <td className="admin-mono">{row.grossProfit > 0 ? percentText(row.marginPercent) : '—'}</td>
                </tr>)}</tbody>
              </table></div>
            </div>
          ))}
        </div>

        {(d.profit.staffConsumptions?.length ?? 0) > 0 && <div data-testid="profit-staff-consumption">
          <h3>مسحوبات الستاف</h3>
          <p className="subheading">اللي الموظفين خدوه بسعر الستاف: بند إيراد لوحده، وبتكلفته. مش فاتورة، وعشان كده مش في عدد الفواتير.</p>
          <div className="admin-table-scroll"><table className="admin-data-table" data-testid="profit-staff-table">
            <thead><tr><th scope="col">الموظف</th><th scope="col">الصنف</th><th scope="col">الكمية</th><th scope="col">بسعر الستاف</th><th scope="col">التكلفة</th></tr></thead>
            <tbody>{d.profit.staffConsumptions!.map((c) => <tr key={`${c.staffUserId}-${c.productId}`}>
              <td><strong>{c.staffName || 'موظف'}</strong></td><td>{c.productName}</td><td className="admin-mono">{n(c.quantity)}</td>
              <td className="admin-mono">{m(c.amount)}</td><td className="admin-mono">{m(c.cost)}</td>
            </tr>)}</tbody>
          </table></div>
        </div>}

        <div className={styles.cards}>
          <div className={`admin-table-card ui-card ${styles.noTop}`}>
            <h3><TrendingUp aria-hidden="true" size={16} /> أعلى ٥ هوامش</h3>
            {best.length === 0 ? <p className={styles.empty}>لا توجد بيانات.</p> : <div className={styles.marginList}>{best.map((row) => <div key={row.productId} className={styles.row}><span className={styles.name} title={row.name}>{row.name}</span><span className={styles.value}>{row.marginPercent > 0 ? percentText(row.marginPercent) : '—'} · {m(row.profit)}{row.cost === 0 && <em> · بدون تكلفة مسجلة</em>}</span></div>)}</div>}
          </div>
          <div className={`admin-table-card ui-card ${styles.noTop}`}>
            <h3><TrendingDown aria-hidden="true" size={16} /> أقل ٥ هوامش</h3>
            {worst.length > 0 && worst.every((row) => row.cost === 0) && <p className={styles.empty} data-testid="no-cost-note">منتجات بلا تكلفة شراء مسجلة هامشها 100٪ دائمًا. سجّل التوريد بتكلفته ليظهر الترتيب الحقيقي.</p>}
            {worst.length === 0 ? <p className={styles.empty}>لا توجد بيانات.</p> : <div className={styles.marginList}>{worst.map((row) => <div key={row.productId} className={styles.row}><span className={styles.name} title={row.name}>{row.name}</span><span className={styles.value}>{row.marginPercent > 0 ? percentText(row.marginPercent) : '—'} · {m(row.profit)}{row.cost === 0 && <em> · بدون تكلفة مسجلة</em>}</span></div>)}</div>}
          </div>
        </div>

        {d.profit.spread && d.profit.spread.categories.length > 0 && <div data-testid="expense-spread">
          <h3>توزيع الفواتير على شهورها (تقريبي)</h3>
          <p className="modal-note">فواتير بتغطي أكتر من شهر (زي الكهرباء والنت) متقسمة على شهورها عشان تشوف تكلفة الشهر تقريبًا. الأرقام دي للاطّلاع بس: لا بتغيّر فاتورة ولا سعر ولا نقدية.</p>
          <div className="admin-table-scroll"><table className="admin-data-table">
            <thead><tr><th scope="col">البند</th><th scope="col">إجمالي الفواتير</th><th scope="col">الشهور</th><th scope="col">شهريًا تقريبي</th></tr></thead>
            <tbody>{d.profit.spread.categories.map((c) => <tr key={c.category}>
              <td>{c.category}</td><td className="admin-mono">{m(c.totalAmount)}</td><td className="admin-mono">{n(c.months)}</td><td className="admin-mono">{m(c.perMonth)}</td>
            </tr>)}</tbody>
          </table></div>
          <p className="modal-note">حصة هذه الفترة من الفواتير الموزعة: <strong className="admin-mono">{m(d.profit.spread.allocatedForPeriod)}</strong> — صافي الفترة بعد التوزيع (تقريبي): <strong className="admin-mono">{m(d.profit.spread.adjustedNetApprox)}</strong></p>
        </div>}
      </details>

      <p className="subheading">الهامش محسوب على الفواتير غير المرتجعة، وبتكلفة الوحدة المحفوظة وقت البيع، فلا يتغير رقم قديم إذا تغيرت تكلفة الشراء اليوم.</p>
    </>}
  </div>
}
