'use client'

import { useState } from 'react'
import { Plus } from 'lucide-react'
import { Alert } from '@/components/ui/alert'
import { PageHeader } from '@/components/ui/page-header'
import { DateField } from '@/components/date-field'
import { formatDay, dayInstant, VENUE_TZ } from '@/lib/dates'
import { useLoad } from '@/components/admin-common'
import { useToast } from '@/components/toast'
import { ErrorDetails } from '@/components/error-details'
import { rawErrorDetails } from '@/lib/error-details'
import { useConfirm } from '@/components/confirm-dialog'
import { listUsers } from '@/lib/ghost-api'
import { TASK_STATUS_AR, cancelTask, createTask, dueLabel, listTasks, type TaskStatus } from '@/lib/api-tasks'
import { Badge } from '@/components/ui/badge'
import { Empty } from '@/components/ui/empty'
import styles from '@/components/admin-tasks.module.css'

type Props = { token: string; timezone: string }

/** The Admin gives a job to one staff member, sees what is open and what was done, and can cancel an open job. */
export function AdminTasks({ token, timezone }: Props) {
  const confirm = useConfirm()
  const [filter, setFilter] = useState<TaskStatus | ''>('Open')
  const [form, setForm] = useState({ staffUserId: '', title: '', details: '', dueDate: '' })
  const [busy, setBusy] = useState(false)
  const [message, setMessage] = useState<{ tone: 'good' | 'bad'; text: string; details?: string } | null>(null)
  const toast = useToast()
  const [reload, setReload] = useState(0)

  const state = useLoad(async () => {
    const [tasks, users] = await Promise.all([listTasks(token, filter || undefined), listUsers(token, { role: 'Staff', isActive: true, pageSize: 100 })])
    return { tasks, staff: users.items.map((u) => ({ id: u.id, name: u.fullName || u.userName })) }
  }, [token, filter, reload])
  const d = state.data
  const showNote = !!d?.tasks.some((t) => t.doneNote)

  async function run(action: () => Promise<unknown>, ok: string) {
    setBusy(true); setMessage(null)
    try { await action(); toast.success(ok); setReload((x) => x + 1); return true }
    catch (error) { setMessage({ tone: 'bad', text: error instanceof Error ? error.message : 'تعذر تنفيذ العملية.', details: rawErrorDetails(error) }); return false }
    finally { setBusy(false) }
  }

  async function submit() {
    if (!form.staffUserId) { setMessage({ tone: 'bad', text: 'اختر الموظف.' }); return }
    if (!form.title.trim()) { setMessage({ tone: 'bad', text: 'اكتب عنوان المهمة.' }); return }
    const ok = await run(() => createTask(token, { staffUserId: form.staffUserId, title: form.title.trim(), details: form.details.trim() || null, dueDate: form.dueDate || null }), 'تم تكليف الموظف بالمهمة.')
    if (ok) setForm({ ...form, title: '', details: '', dueDate: '' })
  }

  async function cancel(id: string, title: string) {
    if (!(await confirm({ title: 'إلغاء المهمة', message: `سيتم إلغاء مهمة «${title}» ولن تظهر للموظف.`, confirmLabel: 'إلغاء المهمة', cancelLabel: 'رجوع', danger: true }))) return
    await run(() => cancelTask(token, id), 'تم إلغاء المهمة.')
  }

  return (
    <div className="admin-page-content">
      <PageHeader title="المهام" description="كلّف موظفًا بمهمة محددة، وتابع ما تم تنفيذه." />
      {message && <Alert variant={message.tone === 'good' ? 'success' : 'warning'}><div>{message.text}<ErrorDetails text={message.details} /></div></Alert>}
      {state.error && <Alert variant="warning">{state.error}</Alert>}

      <div className={`ui-card ui-card--padded ${styles.card}`}>
        <div className={styles.head}><h3>مهمة جديدة</h3><span>{d?.staff.length ?? 0} موظف</span></div>
        <div className={`form-grid ${styles.form}`}>
          <label>الموظف
            <select value={form.staffUserId} onChange={(e) => setForm({ ...form, staffUserId: e.target.value })} data-testid="task-staff">
              <option value="">اختر الموظف</option>
              {d?.staff.map((s) => <option key={s.id} value={s.id}>{s.name}</option>)}
            </select>
          </label>
          <label>عنوان المهمة
            <input value={form.title} maxLength={120} onChange={(e) => setForm({ ...form, title: e.target.value })} placeholder="مثال: جرد الثلاجة" data-testid="task-title" />
          </label>
          <label>اليوم المطلوب (اختياري)
            <DateField value={form.dueDate} timezone={timezone} onChange={(v) => setForm({ ...form, dueDate: v })} />
          </label>
          <label>تفاصيل (اختياري)
            <input value={form.details} maxLength={1000} onChange={(e) => setForm({ ...form, details: e.target.value })} />
          </label>
        </div>
        <div className={styles.actions}><button type="button" className="admin-primary-button" onClick={submit} disabled={busy} data-testid="task-create"><Plus size={14} aria-hidden="true" /> تكليف بالمهمة</button></div>
      </div>

      <div className={`admin-table-tools ${styles.tools}`}>
        <label className="admin-filter">الحالة
          <select value={filter} onChange={(e) => setFilter(e.target.value as TaskStatus | '')}>
            <option value="Open">المفتوحة</option>
            <option value="Done">التي تمت</option>
            <option value="Cancelled">الملغاة</option>
            <option value="">الكل</option>
          </select>
        </label>
      </div>

      {state.loading && <p>جارٍ التحميل…</p>}
      {!state.loading && (d?.tasks.length ?? 0) === 0 ? <Empty title="لا توجد مهام في هذه القائمة." /> : (
        <div className="admin-table-scroll">
          <table className="admin-data-table" data-testid="task-rows">
            <thead><tr><th scope="col">المهمة</th><th scope="col">الموظف</th><th scope="col">اليوم المطلوب</th><th scope="col">الحالة</th>{showNote && <th scope="col">ملاحظة الموظف</th>}<th scope="col" /></tr></thead>
            <tbody>
              {d?.tasks.map((t) => {
                const due = t.status === 'Open' ? dueLabel(t.dueDate) : null
                return <tr key={t.id}>
                  <td><strong>{t.title}</strong>{t.details && <small className={styles.details}>{t.details}</small>}</td>
                  <td>{t.assignedToName}</td>
                  <td className={`${styles.num} ${due?.late ? styles.late : ''}`}>{due ? due.text : t.dueDate ? formatDay(dayInstant(t.dueDate.slice(0, 10)), VENUE_TZ) : '—'}</td>
                  <td data-testid="task-status"><Badge tone={t.status === 'Done' ? 'success' : t.status === 'Cancelled' ? 'neutral' : 'info'} dot>{TASK_STATUS_AR[t.status]}</Badge></td>
                  {showNote && <td>{t.doneNote ?? '—'}</td>}
                  <td>{t.status === 'Open' && <button type="button" className="admin-secondary-button" disabled={busy} onClick={() => cancel(t.id, t.title)}>إلغاء</button>}</td>
                </tr>
              })}
            </tbody>
          </table>
        </div>
      )}
    </div>
  )
}
