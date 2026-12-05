'use client'

import { useToast } from '@/components/toast'
import { ErrorDetails } from '@/components/error-details'
import { rawErrorDetails } from '@/lib/error-details'
import { useState, type FormEvent } from 'react'
import { PageHeader } from '@/components/ui/page-header'
import { Status, useLoad, when } from '@/components/admin-common'
import { type DigitMode } from '@/lib/admin-format'
import { createStaffUser, listUsers, setWelcomeName, resetStaffPassword, setStaffActive, type ApiPaged, type ApiUser } from '@/lib/ghost-api'
import { PASSWORD_HINT, PASSWORD_MAX_LENGTH, PASSWORD_MIN_LENGTH } from '@/lib/password-hint'
import { useConfirm } from '@/components/confirm-dialog'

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
  return <div className="admin-page-content">
    <PageHeader title="المستخدمون والصلاحيات" description="الأدوار في النظام: مدير وموظف فقط. إدارة حسابات الموظفين من هنا؛ حسابات المدير للقراءة فقط." />
    <form onSubmit={(e) => void create(e)} aria-label="إضافة موظف">
      <h2>إضافة موظف</h2>
      <label>اسم المستخدم <input required maxLength={64} value={userName} onChange={(e) => setUserName(e.target.value)} autoComplete="off" /></label>{' '}
      <label>الاسم الكامل <input required maxLength={128} value={fullName} onChange={(e) => setFullName(e.target.value)} autoComplete="off" /></label>{' '}
      <label>كلمة المرور المبدئية <input required type="password" minLength={PASSWORD_MIN_LENGTH} maxLength={PASSWORD_MAX_LENGTH} value={password} onChange={(e) => setPassword(e.target.value)} autoComplete="new-password" /></label>{' '}
      <button type="submit" disabled={busy}>إنشاء</button>
      <p><small>{PASSWORD_HINT}</small></p>
    </form>
    {error && <p role="alert" className="admin-login-error">{error}</p>}
    {error && <ErrorDetails text={errorDetails} />}
    <Status loading={state.loading} error={state.error} errorDetails={state.errorDetails} />
    {items.length > 0 && <div className="admin-table-scroll"><table className="admin-data-table">
      <thead><tr><th scope="col">اسم المستخدم</th><th scope="col">الاسم</th><th scope="col">اسم الترحيب</th><th scope="col">الدور</th><th scope="col">الحالة</th><th scope="col">تغيير كلمة المرور عند الدخول</th><th scope="col">أُنشئ</th><th scope="col"><span className="sr-only">إجراءات</span></th></tr></thead>
      <tbody>{items.map((u) => <tr key={u.id}>
        <td className="admin-mono">{u.userName}</td><td>{u.fullName}</td><td>{u.welcomeName ? `مرحبا يا ${u.welcomeName}` : '—'}</td><td>{roleLabel(u.role)}</td><td>{u.isActive ? 'نشط' : 'موقوف'}</td><td>{u.mustChangePassword ? 'مطلوب' : 'لا'}</td><td>{when(u.createdAt, timezone)}</td>
        <td><button type="button" disabled={busy} onClick={() => { setWelcomeFor(welcomeFor === u.id ? null : u.id); setWelcomeDraft(u.welcomeName ?? '') }}>اسم الترحيب</button>{' '}
          {welcomeFor === u.id && <div><label>اسم الترحيب <input maxLength={60} value={welcomeDraft} onChange={(e) => setWelcomeDraft(e.target.value)} aria-label={`اسم الترحيب لـ ${u.userName}`} /></label> <button type="button" disabled={busy} onClick={async () => { if (await run(() => setWelcomeName(token, u.id, welcomeDraft.trim()), welcomeDraft.trim() ? 'تم حفظ اسم الترحيب.' : 'تم مسح اسم الترحيب.')) setWelcomeFor(null) }}>حفظ</button> <small>سيبه فاضي لو عايز الترحيب بالاسم الكامل.</small></div>}
          {u.role === 'Staff' && <>
          <button type="button" disabled={busy} onClick={() => { setResetFor(resetFor === u.id ? null : u.id); setResetPasswordValue('') }}>تغيير كلمة المرور</button>{' '}
          <button type="button" disabled={busy} onClick={async () => { if (await confirm({ title: u.isActive ? 'إيقاف حساب' : 'تفعيل حساب', danger: u.isActive, confirmLabel: u.isActive ? 'إيقاف' : 'تفعيل', message: u.isActive ? 'إيقاف هذا الحساب وإنهاء جلساته؟' : 'إعادة تفعيل هذا الحساب؟' })) void run(() => setStaffActive(token, u.id, !u.isActive), u.isActive ? 'تم إيقاف الحساب.' : 'تم تفعيل الحساب.') }}>{u.isActive ? 'إيقاف' : 'تفعيل'}</button>
          {resetFor === u.id && <div><label>كلمة المرور الجديدة <input type="password" minLength={PASSWORD_MIN_LENGTH} maxLength={PASSWORD_MAX_LENGTH} value={resetPassword} onChange={(e) => setResetPasswordValue(e.target.value)} autoComplete="new-password" aria-label={`كلمة مرور جديدة لـ ${u.userName}`} /></label> <button type="button" disabled={busy || !resetPassword} onClick={() => void reset(u.id)}>حفظ</button></div>}
        </>}</td>
      </tr>)}</tbody>
    </table></div>}
  </div>
}
