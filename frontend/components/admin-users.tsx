'use client'

import { useToast } from '@/components/toast'
import { ErrorDetails } from '@/components/error-details'
import { rawErrorDetails } from '@/lib/error-details'
import { useState, type FormEvent } from 'react'
import { PageHeader } from '@/components/ui/page-header'
import { Status, useLoad, when } from '@/components/admin-common'
import { type DigitMode } from '@/lib/admin-format'
import { createStaffUser, listUsers, setWelcomeName, resetStaffPassword, setStaffActive, type ApiPaged, type ApiUser } from '@/lib/ghost-api'
import { useConfirm } from '@/components/confirm-dialog'
import { Card } from '@/components/ui/card'
import { Badge } from '@/components/ui/badge'
import { Button } from '@/components/ui/button'
import styles from '@/components/admin-users.module.css'

type Props = { token: string; digits: DigitMode; timezone: string }
const roleLabel = (r: string | null) => r === 'Admin' ? 'مدير' : r === 'Staff' ? 'موظف' : r ?? '—'

/** Users: list from GET /api/users, create Staff, reset a Staff password, deactivate/activate. Admin accounts are read only here. */
export function AdminUsers({ token, timezone }: Props) {
  const confirm = useConfirm()
  const [revision, setRevision] = useState(0)
  const state = useLoad<ApiPaged<ApiUser>>(() => listUsers(token, { pageSize: 100 }), [token, revision])
  const [userName, setUserName] = useState('')
  const [fullName, setFullName] = useState('')
  const [password, setPassword] = useState('')
  const toast = useToast()
  const [error, setError] = useState('')
  const [errorDetails, setErrorDetails] = useState<string | undefined>()
  const [busy, setBusy] = useState(false)
  const [resetFor, setResetFor] = useState<string | null>(null)
  const [resetPassword, setResetPasswordValue] = useState('')
  const [welcomeFor, setWelcomeFor] = useState<string | null>(null)
  const [welcomeDraft, setWelcomeDraft] = useState('')

  async function run(action: () => Promise<unknown>, done: string) {
    setBusy(true); setError(''); setErrorDetails(undefined)
    try { await action(); toast.success(done); setRevision((r) => r + 1); return true }
    catch (e) { setError(e instanceof Error ? e.message : 'تعذر تنفيذ العملية.'); setErrorDetails(rawErrorDetails(e)); return false }
    finally { setBusy(false) }
  }
  async function create(event: FormEvent) {
    event.preventDefault()
    if (await run(() => createStaffUser(token, { userName: userName.trim(), fullName: fullName.trim(), initialPassword: password }), 'تم إنشاء حساب الموظف. سيُطلب منه تغيير كلمة المرور عند أول دخول.')) { setUserName(''); setFullName(''); setPassword('') }
  }
  async function reset(id: string) {
    if (await run(() => resetStaffPassword(token, id, resetPassword), 'تم تغيير كلمة المرور. سيُطلب من الموظف تغييرها عند الدخول التالي، وتم إنهاء جلساته الحالية.')) { setResetFor(null); setResetPasswordValue('') }
  }
  const items = state.data?.items ?? []
  return <div className={`admin-page-content ${styles.screen}`} data-testid="users-page">
    <PageHeader title="المستخدمون والصلاحيات" description="الأدوار في النظام: مدير وموظف فقط. إدارة حسابات الموظفين من هنا؛ حسابات المدير للقراءة فقط." />
    <Card className={styles.formCard}>
      <form className={styles.form} onSubmit={(e) => void create(e)} aria-label="إضافة موظف" data-testid="users-create-form">
        <h2 className={styles.formTitle}>إضافة موظف</h2>
        <div className={styles.fields}>
          <label>اسم المستخدم <input required maxLength={64} data-testid="users-create-username" value={userName} onChange={(e) => setUserName(e.target.value)} autoComplete="off" /></label>
          <label>الاسم الكامل <input required maxLength={128} data-testid="users-create-fullname" value={fullName} onChange={(e) => setFullName(e.target.value)} autoComplete="off" /></label>
          <label>كلمة المرور المبدئية <input required type="password" minLength={8} maxLength={128} data-testid="users-create-password" value={password} onChange={(e) => setPassword(e.target.value)} autoComplete="new-password" /></label>
          <p className={styles.hint}>12 حرفًا على الأقل مع حرف كبير وصغير ورقم ورمز. يُطلب من الموظف تغييرها عند أول دخول.</p>
          <div className={styles.actions}>
            <Button type="submit" data-testid="users-create-submit" disabled={busy}>إنشاء</Button>
          </div>
        </div>
      </form>
    </Card>
    {error && <p role="alert" className="admin-login-error" data-testid="users-create-error">{error}</p>}
    {error && <ErrorDetails text={errorDetails} />}
    <Status loading={state.loading} error={state.error} errorDetails={state.errorDetails} />
    {items.length > 0 && <div className="admin-table-scroll"><table className={`admin-data-table ${styles.table}`} data-testid="users-table">
      <thead><tr><th scope="col">اسم المستخدم</th><th scope="col">الاسم</th><th scope="col">اسم الترحيب</th><th scope="col">الدور</th><th scope="col">الحالة</th><th scope="col">تغيير كلمة المرور عند الدخول</th><th scope="col">أُنشئ</th><th scope="col"><span className="sr-only">إجراءات</span></th></tr></thead>
      <tbody>{items.map((u) => <tr key={u.id} data-testid="users-row" data-user-name={u.userName}>
        <td className="admin-mono" data-testid="users-row-username">{u.userName}</td><td>{u.fullName}</td><td>{u.welcomeName ? `مرحبا يا ${u.welcomeName}` : '—'}</td><td><Badge tone={u.role === 'Admin' ? 'gold' : 'neutral'}>{roleLabel(u.role)}</Badge></td><td data-testid="users-row-state">{u.isActive ? <Badge tone="success">نشط</Badge> : <Badge tone="warning">موقوف</Badge>}</td><td>{u.mustChangePassword ? 'مطلوب' : 'لا'}</td><td>{when(u.createdAt, timezone)}</td>
        <td><div className={styles.actions}>
          <Button variant="secondary" size="sm" data-testid="users-welcome-toggle" disabled={busy} onClick={() => { setWelcomeFor(welcomeFor === u.id ? null : u.id); setWelcomeDraft(u.welcomeName ?? '') }}>اسم الترحيب</Button>
          {u.role === 'Staff' && <>
          <Button variant="secondary" size="sm" data-testid="users-reset-toggle" disabled={busy} onClick={() => { setResetFor(resetFor === u.id ? null : u.id); setResetPasswordValue('') }}>تغيير كلمة المرور</Button>
          <Button variant={u.isActive ? 'danger' : 'secondary'} size="sm" data-testid="users-toggle-active" disabled={busy} onClick={async () => { if (await confirm({ title: u.isActive ? 'إيقاف حساب' : 'تفعيل حساب', danger: u.isActive, confirmLabel: u.isActive ? 'إيقاف' : 'تفعيل', message: u.isActive ? 'إيقاف هذا الحساب وإنهاء جلساته؟' : 'إعادة تفعيل هذا الحساب؟' })) void run(() => setStaffActive(token, u.id, !u.isActive), u.isActive ? 'تم إيقاف الحساب.' : 'تم تفعيل الحساب.') }}>{u.isActive ? 'إيقاف' : 'تفعيل'}</Button>
          </>}
        </div>
          {welcomeFor === u.id && <div className={styles.inlineForm}><label>اسم الترحيب <input maxLength={60} data-testid="users-welcome-input" value={welcomeDraft} onChange={(e) => setWelcomeDraft(e.target.value)} aria-label={`اسم الترحيب لـ ${u.userName}`} /></label> <Button variant="secondary" size="sm" data-testid="users-welcome-save" disabled={busy} onClick={async () => { if (await run(() => setWelcomeName(token, u.id, welcomeDraft.trim()), welcomeDraft.trim() ? 'تم حفظ اسم الترحيب.' : 'تم مسح اسم الترحيب.')) setWelcomeFor(null) }}>حفظ</Button> <small>سيبه فاضي لو عايز الترحيب بالاسم الكامل.</small></div>}
          {u.role === 'Staff' && resetFor === u.id && <div className={styles.inlineForm}><label>كلمة المرور الجديدة <input type="password" minLength={8} maxLength={128} data-testid="users-reset-input" value={resetPassword} onChange={(e) => setResetPasswordValue(e.target.value)} autoComplete="new-password" aria-label={`كلمة مرور جديدة لـ ${u.userName}`} /></label> <Button variant="secondary" size="sm" data-testid="users-reset-save" disabled={busy || !resetPassword} onClick={() => void reset(u.id)}>حفظ</Button></div>}
        </td>
      </tr>)}</tbody>
    </table></div>}
  </div>
}
