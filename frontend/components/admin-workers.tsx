'use client'

import { useState } from 'react'
import { PageHeader } from '@/components/ui/page-header'
import { Button } from '@/components/ui/button'
import { Empty } from '@/components/ui/empty'
import { Status, useLoad } from '@/components/admin-common'
import { ErrorDetails } from '@/components/error-details'
import { useToast } from '@/components/toast'
import { formatCurrency, todayYmd, type DigitMode } from '@/lib/admin-format'
import { getWorkerBalances, setWorkerDays, setWorkerWage } from '@/lib/api-v2'
import { parseMoney } from '@/lib/money'
import { rawErrorDetails } from '@/lib/error-details'

type Props = { token: string; digits: DigitMode; timezone: string }

/** Workers who take cash from the drawer. The daily wage and the balance exist only on this admin page. balance = wage x days worked - withdrawn, for the chosen month. */
export function AdminWorkers({ token, digits, timezone }: Props) {
  const [month, setMonth] = useState(() => todayYmd(timezone).slice(0, 7))
  const [tick, setTick] = useState(0)
  const [wage, setWage] = useState<Record<string, string>>({})
  const [days, setDays] = useState<Record<string, string>>({})
  const [busy, setBusy] = useState('')
  const [error, setError] = useState('')
  const [errorDetails, setErrorDetails] = useState<string | undefined>()
  const toast = useToast()
  const list = useLoad(() => getWorkerBalances(token, month), [month, tick, token])
  const m = (v: number) => formatCurrency(v, digits)

  async function run(id: string, ok: string, call: () => Promise<unknown>) {
    setBusy(id); setError(''); setErrorDetails(undefined)
    try { await call(); toast.success(ok); setTick((t) => t + 1) }
    catch (e) { setError(e instanceof Error ? e.message : 'تعذر الحفظ.'); setErrorDetails(rawErrorDetails(e)) }
    finally { setBusy('') }
  }
  function saveWage(id: string, name: string) {
    const v = parseMoney(wage[id] ?? '')
    if (!Number.isFinite(v) || v < 0) { setError('اكتب مرتبًا يوميًا صحيحًا.'); return }
    void run(id + 'w', `مرتب ${name} اليومي الآن ${m(v)}`, async () => { await setWorkerWage(token, id, { dailyWage: v, effectiveFrom: todayYmd(timezone) }); setWage((d) => { const n = { ...d }; delete n[id]; return n }) })
  }
  function saveDays(id: string, name: string) {
    const raw = (days[id] ?? '').trim()
    const v = Number(raw)
    if (raw === '' || !Number.isInteger(v) || v < 0 || v > 31) { setError('أيام العمل رقم صحيح من 0 إلى 31.'); return }
    void run(id + 'd', `تم حفظ ${v} يوم عمل لـ ${name}`, async () => { await setWorkerDays(token, id, { month, daysWorked: v }); setDays((d) => { const n = { ...d }; delete n[id]; return n }) })
  }

  return <div className="admin-page-content">
    <PageHeader title="العاملون والمسحوبات" description="رصيد كل عامل = المرتب اليومي × أيام العمل − ما سحبه من الدرج في الشهر. هذه الصفحة للأدمن فقط." />
    <div className="admin-table-tools no-print"><label>الشهر<input type="month" value={month} onChange={(e) => setMonth(e.target.value)} aria-label="الشهر" /></label></div>
    {error && <p role="alert" className="admin-login-error">{error}<ErrorDetails text={errorDetails} /></p>}
    <Status loading={list.loading} error={list.error} errorDetails={list.errorDetails} />
    {list.data && (list.data.length === 0 ? <Empty title="لا يوجد عاملون" description="يضيف الموظف العامل مرة واحدة من صفحة «مسحوبات العاملين»." /> : list.data.map((w) => <div key={w.workerId} className="worker-card ui-card" data-testid="worker-card">
      <div className="worker-head"><strong>{w.name}</strong><span className={`worker-balance ${w.balance < 0 ? 'is-negative' : ''}`} data-testid="worker-balance">{w.balance < 0 ? 'عليه ' : 'له '}<b className="admin-mono">{m(Math.abs(w.balance))}</b></span></div>
      <dl className="calm-detail-list worker-figures">
        <div><dt>المرتب اليومي</dt><dd className="admin-mono">{w.dailyWage === null ? 'غير محدد' : m(w.dailyWage)}</dd></div>
        <div><dt>أيام العمل</dt><dd className="admin-mono">{w.daysWorked}</dd></div>
        <div><dt>المستحق</dt><dd className="admin-mono">{m(w.earned)}</dd></div>
        <div><dt>المسحوب</dt><dd className="admin-mono">{m(w.withdrawn)}</dd></div>
      </dl>
      <div className="worker-edit">
        <input inputMode="decimal" dir="ltr" placeholder="مرتب يومي جديد" value={wage[w.workerId] ?? ''} onChange={(e) => setWage((d) => ({ ...d, [w.workerId]: e.target.value }))} aria-label={`المرتب اليومي لـ ${w.name}`} />
        <Button size="sm" variant="secondary" disabled={busy === w.workerId + 'w' || !(wage[w.workerId] ?? '').trim()} onClick={() => saveWage(w.workerId, w.name)}>حفظ المرتب</Button>
        <input inputMode="numeric" dir="ltr" placeholder="أيام العمل في الشهر" value={days[w.workerId] ?? ''} onChange={(e) => setDays((d) => ({ ...d, [w.workerId]: e.target.value }))} aria-label={`أيام عمل ${w.name}`} />
        <Button size="sm" variant="secondary" disabled={busy === w.workerId + 'd' || !(days[w.workerId] ?? '').trim()} onClick={() => saveDays(w.workerId, w.name)}>حفظ الأيام</Button>
      </div>
    </div>))}
  </div>
}
