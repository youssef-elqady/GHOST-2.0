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
import { getSpecialPrices, getSpecialUses, setProductSpecialPrice, setRateSpecialPrice } from '@/lib/api-v2'
import { parseMoney } from '@/lib/money'
import { rawErrorDetails } from '@/lib/error-details'

type Props = { token: string; digits: DigitMode; timezone: string }
const playLabel: Record<string, string> = { Single: 'فردي', Multi: 'متعدد', Movie: 'فيلم' }

/** Special prices for close people and the owners. The daily page is the first tab: who got a special price, when, and what it cost. */
export function AdminSpecialPrices({ token, digits, timezone }: Props) {
  const [tab, setTab] = useState<'uses' | 'list'>('uses')
  return <div className="admin-page-content">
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
    <div className="admin-table-tools no-print">
      <DateField label="اليوم" ariaLabel="اليوم" value={date} timezone={timezone} digits={digits} onChange={(v) => { setDate(v); setWho('') }} />
      <select value={who} onChange={(e) => setWho(e.target.value)} aria-label="المستفيد"><option value="">كل المستفيدين</option>{names.map((n) => <option key={n} value={n}>{n}</option>)}</select>
    </div>
    <Status loading={list.loading} error={list.error} errorDetails={list.errorDetails} />
    {list.data && <>
      <div className="admin-stat-grid admin-stat-grid--three">
        <div className="admin-stat-card ui-card"><p>عدد الاستخدامات</p><strong className="admin-mono" data-testid="special-count">{list.data.count}</strong></div>
        <div className="admin-stat-card ui-card"><p>إجمالي الفرق عن السعر العادي</p><strong className="admin-mono" data-testid="special-diff">{m(list.data.totalDifference)}</strong></div>
      </div>
      {rows.length === 0 ? <Empty title="لا توجد استخدامات في هذا اليوم" description="تظهر هنا كل فاتورة بسعر خاص مع اسم المستفيد." /> : rows.map((x) => <div key={x.saleId} className="invoice-row special-use-row" data-testid="special-row">
        <strong>{x.customerName}</strong>
        <span className="calm-device-rate"><bdi>{x.invoiceNumber}</bdi></span>
        <span className="calm-device-rate">{when(x.at, timezone)}</span>
        <span className="calm-device-rate">{x.cashierName ?? '—'}</span>
        <span className="admin-mono">{m(x.total)} <small>(الفرق {m(x.difference)})</small></span>
      </div>)}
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
    <p className="subheading">ضع سعرًا خاصًا للأصناف التي تريدها فقط. الصنف الذي بلا سعر خاص يُباع بسعره العادي حتى للمقربين. الموظف لا يرى هذه القائمة.</p>
    {error && <p role="alert" className="admin-login-error">{error}<ErrorDetails text={errorDetails} /></p>}
    <Status loading={list.loading} error={list.error} errorDetails={list.errorDetails} />
    {list.data && <>
      <h3>المنتجات</h3>
      {list.data.products.length === 0 ? <Empty title="لا توجد منتجات" description="أضف المنتجات أولًا." /> : list.data.products.map((p) => <div key={p.productId} className="invoice-row special-edit-row" data-testid="special-product-row">
        <strong>{p.name}</strong>
        <span className="calm-device-rate">العادي {m(p.salePrice)}</span>
        <input inputMode="decimal" dir="ltr" placeholder="بدون" value={field(p.productId, p.specialPrice)} onChange={(e) => setDrafts((d) => ({ ...d, [p.productId]: e.target.value }))} aria-label={`السعر الخاص لـ ${p.name}`} />
        <Button size="sm" variant="secondary" disabled={busy === p.productId || (drafts[p.productId] === undefined)} onClick={() => void save(p.productId, p.name, p.salePrice, (v) => setProductSpecialPrice(token, p.productId, v))}>حفظ</Button>
      </div>)}
      <h3>الأجهزة (سعر الساعة)</h3>
      {list.data.deviceRates.length === 0 ? <Empty title="لا توجد أسعار أجهزة" description="اضبط أسعار الأجهزة أولًا." /> : list.data.deviceRates.map((r) => <div key={r.rateId} className="invoice-row special-edit-row" data-testid="special-rate-row">
        <strong>{r.deviceName} · {playLabel[r.playType] ?? r.playType}</strong>
        <span className="calm-device-rate">العادي {m(r.hourlyRate)} / ساعة</span>
        <input inputMode="decimal" dir="ltr" placeholder="بدون" value={field(r.rateId, r.specialHourlyRate)} onChange={(e) => setDrafts((d) => ({ ...d, [r.rateId]: e.target.value }))} aria-label={`السعر الخاص لساعة ${r.deviceName}`} />
        <Button size="sm" variant="secondary" disabled={busy === r.rateId || (drafts[r.rateId] === undefined)} onClick={() => void save(r.rateId, r.deviceName, r.hourlyRate, (v) => setRateSpecialPrice(token, r.rateId, v))}>حفظ</Button>
      </div>)}
    </>}
  </>
}
