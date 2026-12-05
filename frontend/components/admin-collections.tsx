'use client'

import { useEffect, useMemo, useRef, useState } from 'react'
import { parseMoney } from '@/lib/money'
import { PageHeader } from '@/components/ui/page-header'
import { DateField } from '@/components/date-field'
import { Status, useLoad } from '@/components/admin-common'
import { formatCurrency, todayYmd, type DigitMode } from '@/lib/admin-format'
import { collectFromTreasury, getShiftReport, getTreasuryPool, newIdempotencyKey, type ApiTreasuryPool } from '@/lib/ghost-api'
import { summarizeByPeriod, summarizeCollections, type PeriodGranularity } from '@/lib/collections'
import { AdminWithdrawalLabels } from '@/components/admin-withdrawal-labels'

type Props = { token: string; digits: DigitMode; timezone: string }

const pad = (n: number) => String(n).padStart(2, '0')
// Venue days (Africa/Cairo), not the browser's: see admin-expenses for why.
const localDay = (d: Date, timezone: string) => todayYmd(timezone, d)
const daysAgo = (n: number) => { const d = new Date(); d.setDate(d.getDate() - n); return d }
const monthsAgo = (n: number) => { const d = new Date(); d.setMonth(d.getMonth() - n); d.setDate(1); return d }
const monthStart = (timezone: string) => `${todayYmd(timezone).slice(0, 7)}-01`
const dayStart = (d: string) => new Date(`${d}T00:00:00`).toISOString()
const dayEnd = (d: string) => { const x = new Date(`${d}T00:00:00`); x.setDate(x.getDate() + 1); return x.toISOString() }

const OUT_LABELS: Record<string, string> = { withdrawals: 'مسحوبات العاملين', expenses: 'مصروفات', supplierPayments: 'دفعات موردين', stockPurchases: 'مشتريات مخزون', refunds: 'مرتجعات' }
const GRANULARITY_LABELS: { key: PeriodGranularity; label: string }[] = [{ key: 'month', label: 'شهري' }, { key: 'quarter', label: 'ربع سنوي' }, { key: 'half', label: 'نصف سنوي' }]

/** What came into the drawers and what went out, per period, from the recorded shifts. Read only. */
/** Taking the owner's money out of the drawer. This is what feeds the next opening balance: the drawer starts with what is left. */
function CollectFromDrawer({ token, m, onDone }: { token: string; m: (v: number) => string; onDone: () => void }) {
  const [pool, setPool] = useState<ApiTreasuryPool | null>(null)
  const [amount, setAmount] = useState('')
  const [reason, setReason] = useState('')
  const [busy, setBusy] = useState(false)
  const [msg, setMsg] = useState<{ ok: boolean; text: string } | null>(null)
  const key = useRef(newIdempotencyKey())
  const load = () => { getTreasuryPool(token).then(setPool, () => setPool(null)) }
  useEffect(() => { load() }, [token])
  const value = parseMoney(amount)
  const valid = Number.isFinite(value) && value > 0 && Math.round(value * 100) === value * 100 && value <= (pool?.poolTotal ?? 0) && reason.trim().length > 0
  const submit = async () => {
    if (!valid || busy) return
    setBusy(true); setMsg(null)
    try {
      const r = await collectFromTreasury(token, value, reason.trim(), key.current)
      key.current = newIdempotencyKey(); setAmount(''); setReason('')
      setMsg({ ok: true, text: `تم تحصيل ${m(r.amount)}. المتبقي في الخزنة ${m(r.poolAfter)}، وهو اللي الشيفت الجاي هيفتح بيه.` })
      load(); onDone()
    } catch (e) { setMsg({ ok: false, text: e instanceof Error ? e.message : 'تعذر التحصيل.' }) }
    finally { setBusy(false) }
  }
  if (!pool || pool.poolTotal <= 0) return null
  return <section className="ui-card ui-card--padded" data-testid="collections-collect">
    <h2>تحصيل من الخزنة</h2>
    <p className="subheading">اللي في الخزنة الآن {m(pool.poolTotal)}. التحصيل بيطلع المبلغ من الدرج، والشيفت الجاي بيفتح بالباقي.</p>
    <div className="ov-collect ov-collect--narrow">
      <label>المبلغ<input inputMode="decimal" value={amount} onChange={(e) => setAmount(e.target.value)} data-testid="collections-collect-amount" /></label>
      <button type="button" className="admin-secondary-button" onClick={() => setAmount(String(pool.poolTotal))} data-testid="collections-collect-all">كل المبلغ ({m(pool.poolTotal)})</button>
      <label>السبب<input value={reason} onChange={(e) => setReason(e.target.value)} data-testid="collections-collect-reason" /></label>
      <button type="button" className="admin-primary-button" disabled={!valid || busy} onClick={() => void submit()} data-testid="collections-collect-submit">{busy ? 'جارٍ التحصيل…' : 'تحصيل'}</button>
      {msg && <p role={msg.ok ? 'status' : 'alert'} data-testid="collections-collect-msg">{msg.text}</p>}
    </div>
  </section>
}

export function AdminCollections({ token, digits, timezone }: Props) {
  const [from, setFrom] = useState(() => localDay(monthsAgo(5), timezone))
  const [to, setTo] = useState(() => todayYmd(timezone))
  const [granularity, setGranularity] = useState<PeriodGranularity>('month')
  const valid = !!from && !!to && to >= from
  const [reload, setReload] = useState(0)
  const state = useLoad(async () => (valid ? await getShiftReport(token, dayStart(from), dayEnd(to)) : null), [token, from, to, reload])
  const m = (v: number) => formatCurrency(v, digits)
  const s = useMemo(() => (state.data ? summarizeCollections(state.data) : null), [state.data])
  const periods = useMemo(() => (state.data ? summarizeByPeriod(state.data, granularity, timezone || 'Africa/Cairo') : []), [state.data, granularity, timezone])

  return <div className="admin-page-content">
    <PageHeader title="التحصيل" description="الفلوس اللي دخلت واللي خرجت، كل فترة لوحدها ومقارنة باللي قبلها. رصيد أول الشيفت فلوس منقولة، مش دخل." />
    <div className="admin-table-tools no-print">
      <DateField label="من" ariaLabel="من تاريخ" value={from} timezone={timezone} digits={digits} onChange={setFrom} />
      <DateField label="إلى" ariaLabel="إلى تاريخ" value={to} timezone={timezone} digits={digits} onChange={setTo} />
      <button type="button" className="admin-secondary-button" onClick={() => { setFrom(monthStart(timezone)); setTo(todayYmd(timezone)) }}>هذا الشهر</button>
      <button type="button" className="admin-secondary-button" onClick={() => { setFrom(localDay(monthsAgo(2), timezone)); setTo(todayYmd(timezone)) }}>آخر 3 شهور</button>
      <button type="button" className="admin-secondary-button" onClick={() => { setFrom(localDay(monthsAgo(5), timezone)); setTo(todayYmd(timezone)) }}>آخر 6 شهور</button>
      {!valid && <span role="alert" className="admin-login-error">اختر فترة صحيحة.</span>}
    </div>
    <Status loading={state.loading} error={state.error} errorDetails={state.errorDetails} />
    {s && <>
      <div className="admin-stat-grid">
        <div className="admin-stat-card ui-card" data-testid="collections-collected"><p>المتوقع من المبيعات</p><strong className="admin-mono">{m(s.collected)}</strong></div>
        <div className="admin-stat-card ui-card" data-testid="collections-in-drawer"><p>اللي في الدرج فعلاً (المعدود)</p><strong className="admin-mono">{m(s.inDrawer)}</strong></div>
        <div className="admin-stat-card ui-card" data-testid="collections-shortage"><p>عجز مسجل دين على اللي فتح الشيفت</p><strong className="admin-mono">{m(s.shortage)}</strong></div>
        <div className="admin-stat-card ui-card" data-testid="collections-out"><p>الخارج من الدرج</p><strong className="admin-mono">{m(s.totalOut)}</strong></div>
        <div className="admin-stat-card ui-card" data-testid="collections-net"><p>الصافي النقدي (اللي في الدرج − الخارج)</p><strong className="admin-mono">{m(s.cashNet)}</strong></div>
      </div>
      <p className="subheading" data-testid="collections-shortage-note">العجز مش نقدية: بيتسجل دين على اللي فتح الشيفت، وبيتحصل بعدين. الصافي النقدي بيتحسب على المعدود مش على المتوقع.{s.openCount > 0 ? ` في ${s.openCount} شيفت مفتوح الآن فيه ${m(s.openDrawers)} مش داخلة في المعدود.` : ''}</p>
      {s.surplus > 0 && <p className="subheading" data-testid="collections-surplus">فيه زيادة {m(s.surplus)} في العدّ، محسوبة مع المعدود.</p>}
      <CollectFromDrawer token={token} m={m} onDone={() => setReload((k) => k + 1)} />
      <div className="record-table-wrap"><table className="record-table" data-testid="collections-lines" aria-label="ملخص التحصيل">
        <thead><tr><th scope="col">البند</th><th scope="col">المبلغ</th></tr></thead>
        <tbody>
        <tr><td>مبيعات نقدية</td><td className="admin-mono num">{m(s.salesCash)}</td></tr>
        {s.debtPayments > 0 && <tr><td>سداد ديون</td><td className="admin-mono num">{m(s.debtPayments)}</td></tr>}
        {s.outs.filter((o) => o.amount > 0).map((o) => <tr key={o.key}><td>{OUT_LABELS[o.key]}</td><td className="admin-mono num">−{m(o.amount)}</td></tr>)}
        </tbody>
      </table></div>

      <div className="admin-table-tools no-print" role="group" aria-label="تقسيم الفترات">
        {GRANULARITY_LABELS.map((g) => <button key={g.key} type="button" className={granularity === g.key ? 'admin-secondary-button selected' : 'admin-secondary-button'} aria-pressed={granularity === g.key} onClick={() => setGranularity(g.key)}>{g.label}</button>)}
      </div>
      {periods.length === 0 ? <p>لا توجد شيفتات مسجلة في هذه الفترة.</p> : <div className="admin-table-scroll"><table className="admin-data-table" data-testid="collections-periods">
        <thead><tr>
          <th scope="col">الفترة</th><th scope="col">المحصّل</th><th scope="col">مصروفات</th><th scope="col">مسحوبات العاملين</th>
          <th scope="col">دفعات موردين</th><th scope="col">مشتريات مخزون</th><th scope="col">مرتجعات</th>
          <th scope="col">الصافي</th><th scope="col">عن الفترة اللي قبلها</th>
        </tr></thead>
        <tbody>{periods.map((p) => <tr key={p.key}>
          <td><strong>{p.label}</strong></td>
          <td className="admin-mono">{m(p.collected)}</td>
          <td className="admin-mono">{m(p.expenses)}</td>
          <td className="admin-mono">{m(p.withdrawals)}</td>
          <td className="admin-mono">{m(p.supplierPayments)}</td>
          <td className="admin-mono">{m(p.stockPurchases)}</td>
          <td className="admin-mono">{m(p.refunds)}</td>
          <td className="admin-mono"><strong>{m(p.net)}</strong></td>
          <td className="admin-mono" data-testid={`delta-${p.key}`}>{p.deltaVsPrevious === null ? '—' : <span style={{ color: p.deltaVsPrevious >= 0 ? 'var(--admin-green)' : 'var(--red-text, #b44b4b)' }}>{p.deltaVsPrevious >= 0 ? '+' : '−'}{m(Math.abs(p.deltaVsPrevious))}</span>}</td>
        </tr>)}</tbody>
      </table></div>}
      <p className="subheading">الشيفت بيتحسب في الفترة اللي اتفتح فيها بتوقيت المحل. الأرقام نقدية فعلية من دفتر الشيفتات: الديون مش دخل غير لما تتسدد.</p>
    </>}
    <AdminWithdrawalLabels token={token} digits={digits} from={from} to={to} />
  </div>
}
