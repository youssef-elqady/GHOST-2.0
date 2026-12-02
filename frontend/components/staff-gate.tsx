'use client'

import { useEffect, useState } from 'react'
import { useRouter } from 'next/navigation'
import { AdminLogin } from '@/components/admin-login'
import { StaffDashboard } from '@/components/staff-dashboard'
import { useAdminAuth } from '@/lib/admin-auth'
import { redirectAllowed } from '@/lib/redirect-guard'

/** The operations screen needs a signed-in Staff or Admin user. The token stays in memory; reloads restore it from the refresh cookie. */
export function StaffGate() {
  const { token, user, restoring, logout } = useAdminAuth()
  const router = useRouter()
  const isAdmin = !!user?.roles.includes('Admin')
  const [stuck, setStuck] = useState(false)
  useEffect(() => { if (token && isAdmin) { if (redirectAllowed('to-admin')) router.replace('/admin'); else window.setTimeout(() => setStuck(true), 0) } }, [token, isAdmin, router])
  if (stuck) return <main className="admin-boot" dir="rtl"><p>تعذر تحديد نوع حسابك على هذا الجهاز. سجّل الخروج ثم ادخل من جديد.</p><button type="button" onClick={() => { void logout().then(() => setStuck(false)) }}>تسجيل الخروج</button></main>
  if (restoring) return <main className="admin-boot" aria-live="polite" dir="rtl">جارٍ التحقق من الجلسة…</main>
  if (!token || !user) return <AdminLogin redirectTo="/" audience="staff" />
  if (isAdmin) return <main className="admin-boot" aria-live="polite" dir="rtl">جارٍ فتح لوحة الإدارة…</main>
  return <StaffDashboard token={token} userId={user.id} userName={user.fullName} welcomeName={user.welcomeName ?? null} isAdmin={user.roles.includes('Admin')} onLogout={() => void logout()} />
}
