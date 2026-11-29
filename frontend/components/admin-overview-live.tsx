'use client'

import { PageHeader } from '@/components/ui/page-header'
import { Status, useLoad, when } from '@/components/admin-common'
import { formatCurrency, formatDigits, type DigitMode } from '@/lib/admin-format'
import { getDashboard, getDevices, listAlerts, type ApiAlert, type ApiDashboard, type ApiDevice } from '@/lib/ghost-api'

const startOfToday = () => { const d = new Date(); d.setHours(0, 0, 0, 0); return d }

/** Overview: today's totals (GET /api/reports/dashboard), device counts, and recent alerts. Every number comes from the server. */
export function AdminOverviewLive({ token, digits, timezone }: { token: string; digits: DigitMode; timezone: string }) {
  const state = useLoad<{ dash: ApiDashboard; devices: ApiDevice[]; alerts: ApiAlert[] }>(async () => {
    const from = startOfToday(); const to = new Date(from); to.setDate(to.getDate() + 1)
    const [dash, devices, alerts] = await Promise.all([getDashboard(token, from.toISOString(), to.toISOString()), getDevices(token), listAlerts(token)])
    return { dash, devices, alerts }
  }, [token])
  const d = state.data
  const m = (v: number) => formatCurrency(v, digits)
  return <div className="admin-page-content">
    <PageHeader title="نظرة عامة" description="أرقام اليوم من الخادم مباشرة." />
    <Status loading={state.loading} error={state.error} />
    {d && <>
      <dl>
        <div><dt>فواتير اليوم</dt><dd>{formatDigits(String(d.dash.invoiceCount), digits)}</dd></div>
        <div><dt>إيراد اليوم</dt><dd className="admin-mono">{m(d.dash.grossRevenue)}</dd></div>
        <div><dt>صافي الإيراد</dt><dd className="admin-mono">{m(d.dash.netRevenue)}</dd></div>
        <div><dt>جلسات نشطة الآن</dt><dd>{formatDigits(String(d.dash.activeSessions), digits)}</dd></div>
        <div><dt>استلامات بانتظار المراجعة</dt><dd>{formatDigits(String(d.dash.pendingReceipts), digits)}</dd></div>
        <div><dt>منتجات بانتظار التسعير</dt><dd>{formatDigits(String(d.dash.pendingPricingProducts), digits)}</dd></div>
        <div><dt>الأجهزة (نشطة / الكل)</dt><dd>{formatDigits(`${d.devices.filter((x) => x.isActive).length} / ${d.devices.length}`, digits)}</dd></div>
      </dl>
      <h3>مخزون منخفض</h3>
      {d.dash.lowStock.length === 0 ? <p>لا توجد منتجات منخفضة المخزون.</p> : <ul>{d.dash.lowStock.map((p) => <li key={p.productId}>{p.name}: {formatDigits(String(p.stockQuantity), digits)} (الحد الأدنى {formatDigits(String(p.minStock), digits)})</li>)}</ul>}
      <h3>تنبيهات آخر 7 أيام</h3>
      {d.alerts.length === 0 ? <p>لا توجد تنبيهات.</p> : <ul>{d.alerts.slice(0, 20).map((a, i) => <li key={i}>{when(a.occurredAt, timezone)} · {a.type} · {a.severity}{a.staffName ? ` · ${a.staffName}` : ''} · {m(a.amount)}{a.detail ? ` · ${a.detail}` : ''}</li>)}</ul>}
    </>}
  </div>
}
