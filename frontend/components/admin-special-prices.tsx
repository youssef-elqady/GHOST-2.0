'use client'

import { useState } from 'react'
import { PageHeader } from '@/components/ui/page-header'
import { Button } from '@/components/ui/button'
import { Empty } from '@/components/ui/empty'
import { Status, useLoad, when } from '@/components/admin-common'
import { DateField } from '@/components/date-field'
import { ErrorDetails } from '@/components/error-details'
import { useToast } from '@/components/toast'
import { formatCurrency, todayYmd, type DigitMode } from '@/lib/admin-format'
import row from '@/components/admin-row-list.module.css'
import styles from '@/components/admin-special-prices.module.css'
import { getSpecialPrices, getSpecialUses, setProductSpecialPrice, setRateSpecialPrice } from '@/lib/api-v2'
import { parseMoney } from '@/lib/money'
import { rawErrorDetails } from '@/lib/error-details'

type Props = { token: string; digits: DigitMode; timezone: string }
const playLabel: Record<string, string> = { Single: 'فردي', Multi: 'مالتي', Movie: 'فيلم' }

/** Special prices for close people and the owners. The daily page is the first tab: who got a special price, when, and what it cost. */
export function AdminSpecialPrices({ token, digits, timezone }: Props) {
  const [tab, setTab] = useState<'uses' | 'list'>('uses')
  return <div className={`admin-page-content ${row.screen}`}>
    <PageHeader title="الأسعار الخاصة" description="أسعار مختلفة للمقربين وأصحاب المكان. الموظف يفعّلها وقت البيع ويكتب اسم المستفيد، وأنت ترى كل استخدام هنا." />
    <div className="section-tabs" role="tablist" aria-label="الأسعار الخاصة">
      <button type="button" role="tab" aria-selected={tab === 'uses'} className={tab === 'uses' ? 'is-active' : ''} onClick={() => setTab('uses')}>استخدامات اليوم</button>
      <button type="button" role="tab" aria-selected={tab === 'list'} className={tab === 'list' ? 'is-active' : ''} onClick={() => setTab('list')}>قائمة الأسعار الخاصة</button>
    </div>
    {tab === 'uses' ? <Uses token={token} digits={digits} timezone={timezone} /> : <PriceList token={token} digits={digits} />}
  </div>
}

function Uses({ token, digits, timezone }: Props) {
  const [date, setDate] = useState(() => todayYmd(timezone))
  const [who, setWho] = useState('')
  const list = useLoad(() => getSpecialUses(token, date), [date, token])
  const m = (v: number) => formatCurrency(v, digits)
  const rows = (list.data?.items ?? []).filter((x) => who === '' || x.customerName === who)
  const names = [...new Set((list.data?.items ?? []).map((x) => x.customerName))]
  return <>
    <div className={`admin-table-tools no-print ${styles.tools}`}>
      <DateField label="اليوم" ariaLabel="اليوم" value={date} timezone={timezone} digits={digits} onChange={(v) => { setDate(v); setWho('') }} />
      <select value={who} onChange={(e) => setWho(e.target.value)} aria-label="المستفيد"><option value="">كل المستفيدين</option>{names.map((n) => <option key={n} value={n}>{n}</option>)}</select>
    </div>
    <Status loading={list.loading} error={list.error} errorDetails={list.errorDetails} />
    {list.data && <>
      <div className={styles.stats}>
        <div className="admin-stat-card ui-card"><p>عدد الاستخدامات</p><strong className="admin-mono" data-testid="special-count">{list.data.count}</strong></div>
        <div className="admin-stat-card ui-card"><p>إجمالي الفرق عن السعر العادي</p><strong className="admin-mono" data-testid="special-diff">{m(list.data.totalDifference)}</strong></div>
      </div>
      {rows.length === 0 ? <Empty title="لا توجد استخدامات في هذا اليوم" description="تظهر هنا كل فاتورة بسعر خاص مع اسم المستفيد." /> : <div className={`${row.list} ${styles.colsUses}`}>
        <div className={row.head}><span>المستفيد</span><span>الفاتورة</span><span>الوقت</span><span>الكاشير</span><span>الإجمالي</span></div>
        {rows.map((x) => <div key={x.saleId} className={row.row} data-testid="special-row">
          <span className={row.name} title={x.customerName}>{x.customerName}</span>
          <span className={`${row.num} ${styles.muted}`} title={x.invoiceNumber}><bdi>{x.invoiceNumber}</bdi></span>
          <span className={`${row.num} ${styles.muted}`} title={when(x.at, timezone)}>{when(x.at, timezone)}</span>
          <span className={`${row.num} ${styles.muted}`} title={x.cashierName ?? '—'}>{x.cashierName ?? '—'}</span>
          <span className={row.num}>{m(x.total)} <span className={styles.diff}>(الفرق {m(x.difference)})</span></span>
        </div>)}
      </div>}
    </>}
  </>
}

function PriceList({ token, digits }: { token: string; digits: DigitMode }) {
  const [tick, setTick] = useState(0)
  const [drafts, setDrafts] = useState<Record<string, string>>({})
  const [busy, setBusy] = useState('')
  const [error, setError] = useState('')
  const [errorDetails, setErrorDetails] = useState<string | undefined>()
  const toast = useToast()
  const list = useLoad(() => getSpecialPrices(token), [tick, token])
  const m = (v: number) => formatCurrency(v, digits)

  async function save(id: string, label: string, normal: number, run: (v: number | null) => Promise<unknown>) {
    const raw = (drafts[id] ?? '').trim()
    const v = raw === '' ? null : parseMoney(raw)
    if (v !== null && (!Number.isFinite(v) || v < 0)) { setError('اكتب سعرًا صحيحًا (صفر أو أكثر) أو اتركه فارغًا لإلغاء السعر الخاص.'); return }
    setBusy(id); setError(''); setErrorDetails(undefined)
    try {
      await run(v)
      toast.success(v === null ? `أُلغي السعر الخاص لـ ${label}` : `سعر ${label} الخاص الآن ${m(v)} بدل ${m(normal)}`)
      setDrafts((d) => { const n = { ...d }; delete n[id]; return n }); setTick((t) => t + 1)
    } catch (e) { setError(e instanceof Error ? e.message : 'تعذر الحفظ.'); setErrorDetails(rawErrorDetails(e)) }
    finally { setBusy('') }
  }
  const field = (id: string, current: number | null) => drafts[id] ?? (current === null ? '' : String(current))
  return <>
    <p className={`subheading ${styles.note}`}>ضع سعرًا خاصًا للأصناف التي تريدها فقط. الصنف الذي بلا سعر خاص يُباع بسعره العادي حتى للمقربين. الموظف لا يرى هذه القائمة.</p>
    {error && <p role="alert" className="admin-login-error">{error}<ErrorDetails text={errorDetails} /></p>}
    <Status loading={list.loading} error={list.error} errorDetails={list.errorDetails} />
    {list.data && <>
      <section className={styles.section}>
        <div className={styles.sectionHead}><h3>المنتجات</h3><span>{list.data.products.length} منتج</span></div>
        {list.data.products.length === 0 ? <Empty title="لا توجد منتجات" description="أضف المنتجات أولًا." /> : <div className={`${row.list} ${styles.colsEdit}`}>
          <div className={row.head}><span>الصنف</span><span>السعر العادي</span><span>السعر الخاص</span><span /></div>
          {list.data.products.map((p) => <div key={p.productId} className={row.row} data-testid="special-product-row">
            <span className={row.name} title={p.name}>{p.name}</span>
            <span className={`${row.num} ${styles.muted}`}>العادي {m(p.salePrice)}</span>
            <span><input inputMode="decimal" dir="ltr" placeholder="بدون" className={styles.input} value={field(p.productId, p.specialPrice)} onChange={(e) => setDrafts((d) => ({ ...d, [p.productId]: e.target.value }))} aria-label={`السعر الخاص لـ ${p.name}`} /></span>
            <span className={row.action}><Button size="sm" variant="secondary" disabled={busy === p.productId || (drafts[p.productId] === undefined)} onClick={() => void save(p.productId, p.name, p.salePrice, (v) => setProductSpecialPrice(token, p.productId, v))}>حفظ</Button></span>
          </div>)}
        </div>}
      </section>
      <section className={styles.section}>
        <div className={styles.sectionHead}><h3>الأجهزة (سعر الساعة)</h3><span>{list.data.deviceRates.length} سعر</span></div>
        {list.data.deviceRates.length === 0 ? <Empty title="لا توجد أسعار أجهزة" description="اضبط أسعار الأجهزة أولًا." /> : <div className={`${row.list} ${styles.colsEdit}`}>
          <div className={row.head}><span>الجهاز</span><span>السعر العادي</span><span>السعر الخاص</span><span /></div>
          {list.data.deviceRates.map((r) => <div key={r.rateId} className={row.row} data-testid="special-rate-row">
            <span className={row.name} title={`${r.deviceName} · ${playLabel[r.playType] ?? r.playType}`}>{r.deviceName} · {playLabel[r.playType] ?? r.playType}</span>
            <span className={`${row.num} ${styles.muted}`}>العادي {m(r.hourlyRate)} / ساعة</span>
            <span><input inputMode="decimal" dir="ltr" placeholder="بدون" className={styles.input} value={field(r.rateId, r.specialHourlyRate)} onChange={(e) => setDrafts((d) => ({ ...d, [r.rateId]: e.target.value }))} aria-label={`السعر الخاص لساعة ${r.deviceName}`} /></span>
            <span className={row.action}><Button size="sm" variant="secondary" disabled={busy === r.rateId || (drafts[r.rateId] === undefined)} onClick={() => void save(r.rateId, r.deviceName, r.hourlyRate, (v) => setRateSpecialPrice(token, r.rateId, v))}>حفظ</Button></span>
          </div>)}
        </div>}
      </section>
    </>}
  </>
}
