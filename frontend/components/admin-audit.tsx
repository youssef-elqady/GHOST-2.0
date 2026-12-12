'use client'

import { actorLabel, AUDIT_ACTIONS, ENTITY_TYPES, auditActionLabel, entityTypeLabel } from '@/lib/labels'
import { Fragment, useState } from 'react'
import { PageHeader } from '@/components/ui/page-header'
import { Status, useLoad, when } from '@/components/admin-common'
import { formatDigits, type DigitMode } from '@/lib/admin-format'
import { listAuditLogs, type ApiAuditLog, type ApiPaged } from '@/lib/ghost-api'
import { pageCount } from '@/lib/pagination'
import { Empty } from '@/components/ui/empty'
import styles from '@/components/admin-audit.module.css'

const PAGE_SIZE = 50
type Props = { token: string; digits: DigitMode; timezone: string }

/** Audit trail from GET /api/audit-logs. Read only. Old and new values are shown as recorded. */
export function AdminAuditLogs({ token, digits, timezone }: Props) {
  const [page, setPage] = useState(1)
  const [action, setAction] = useState('')
  const [entityType, setEntityType] = useState('')
  const [open, setOpen] = useState<string | null>(null)
  const [days, setDays] = useState('30')
  const state = useLoad<ApiPaged<ApiAuditLog>>(() => listAuditLogs(token, { action, entityType, from: days ? new Date(Date.now() - Number(days) * 86400000).toISOString() : undefined, page, pageSize: PAGE_SIZE }), [token, page, action, entityType, days])
  const items = state.data?.items ?? []
  const pages = state.data ? pageCount(state.data.totalCount, state.data.pageSize) : 1
  return <div className="admin-page-content" data-testid="audit-page">
    <PageHeader title="سجل التدقيق" description="كل العمليات المسجلة في النظام." />
    <div className={`admin-table-tools ${styles.tools}`}>
      <label className="admin-filter">الفترة <select value={days} onChange={(e) => { setPage(1); setDays(e.target.value) }} aria-label="تصفية حسب الفترة" data-testid="audit-days"><option value="7">آخر 7 أيام</option><option value="30">آخر 30 يومًا</option><option value="90">آخر 90 يومًا</option><option value="">كل الفترات</option></select></label>
      <label className="admin-filter">الإجراء <select value={action} onChange={(e) => { setPage(1); setAction(e.target.value) }} aria-label="تصفية حسب الإجراء" data-testid="audit-action"><option value="">كل الإجراءات</option>{AUDIT_ACTIONS.map((x) => <option key={x} value={x}>{auditActionLabel(x)}</option>)}</select></label>
      <label className="admin-filter">الكيان <select value={entityType} onChange={(e) => { setPage(1); setEntityType(e.target.value) }} aria-label="تصفية حسب الكيان" data-testid="audit-entity"><option value="">كل الكيانات</option>{ENTITY_TYPES.map((x) => <option key={x} value={x}>{entityTypeLabel(x)}</option>)}</select></label>
    </div>
    <Status loading={state.loading} error={state.error} errorDetails={state.errorDetails} />
    {!state.loading && !state.error && items.length === 0 && <Empty title="لا توجد سجلات مطابقة." data-testid="audit-empty" />}
    {items.length > 0 && <div className="admin-table-scroll"><table className="admin-data-table" data-testid="audit-table">
      <thead><tr><th scope="col">الوقت</th><th scope="col">المستخدم</th><th scope="col">الإجراء</th><th scope="col">الكيان</th><th scope="col"><span className="sr-only">إجراءات</span></th></tr></thead>
      <tbody>{items.map((a) => <Fragment key={a.id}>
        <tr data-testid="audit-row"><td className={styles.num}>{when(a.at, timezone)}</td><td>{a.userName ?? actorLabel(a.actorType)}</td><td>{auditActionLabel(a.action)}</td><td>{entityTypeLabel(a.entityType)}</td>
          <td>{(a.oldValues || a.newValues) && <button type="button" data-testid="audit-values-toggle" onClick={() => setOpen(open === a.id ? null : a.id)}>{open === a.id ? 'إخفاء' : 'القيم'}</button>}</td></tr>
        {open === a.id && <tr data-testid="audit-values-panel"><td colSpan={5}><pre dir="ltr" className={styles.values}>{a.oldValues ? `قبل: ${a.oldValues}\n` : ''}{a.newValues ? `بعد: ${a.newValues}` : ''}</pre></td></tr>}
      </Fragment>)}</tbody>
    </table></div>}
    {state.data && <nav aria-label="الصفحات" className={styles.pager}><button type="button" data-testid="audit-prev" disabled={page <= 1} onClick={() => setPage(page - 1)}>السابق</button> <span data-testid="audit-page-count">{formatDigits(`${page} / ${pages}`, digits)}</span> <button type="button" data-testid="audit-next" disabled={page >= pages} onClick={() => setPage(page + 1)}>التالي</button></nav>}
  </div>
}
