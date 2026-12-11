'use client'

import { useTheme } from '@/components/theme-provider'
import { GhostMark } from '@/components/ghost-mark'
import { GhostBackdrop } from '@/components/ghost-backdrop'
import Link from 'next/link'
import { useRouter } from 'next/navigation'
import { useEffect, useMemo, useState } from 'react'
import { ListChecks, Activity, BarChart3, Boxes, CalendarClock, ChevronLeft, FileText, Gamepad2, HandCoins, LayoutDashboard, LogOut, Menu, Moon, Package, PanelRightClose, PanelRightOpen, Receipt, Settings, ShieldCheck, Sun, TrendingUp, Truck, Users, Wallet, X } from 'lucide-react'
import { redirectAllowed } from '@/lib/redirect-guard'
import { useAdminAuth } from '@/lib/admin-auth'
import type { DigitMode } from '@/lib/admin-format'
import { AdminBell } from '@/components/admin-bell'
import { AdminSectionView } from '@/components/admin-section-view'
import { AdminTabs } from '@/components/admin-tabs'

const items = [
  { key: 'overview', label: 'نظرة عامة', icon: LayoutDashboard },
  { key: 'analytics', label: 'التحليلات', icon: BarChart3 },
  { key: 'sessions', label: 'الجلسات', icon: Activity },
  { key: 'devices', label: 'الأجهزة', icon: Gamepad2 },
  { key: 'products', label: 'المنتجات', icon: Package },
  { key: 'inventory', label: 'المخزون', icon: Boxes },
  { key: 'catalog', label: 'الأقسام والخامات', icon: Package },
  { key: 'ingredients', label: 'الخامات', icon: Boxes },
  { key: 'suppliers', label: 'الموردون', icon: Truck },
  { key: 'sales', label: 'المبيعات والفواتير', icon: Wallet },
  { key: 'debts', label: 'الديون', icon: Receipt },
  { key: 'special-prices', label: 'الأسعار الخاصة', icon: Receipt },
  { key: 'workers', label: 'العاملون والمسحوبات', icon: Users },
  { key: 'employees', label: 'الموظفون', icon: Users },
  { key: 'shifts', label: 'الشيفتات', icon: Wallet },
  { key: 'cash-reconciliation', label: 'مطابقة الخزينة', icon: Wallet },
  { key: 'collections', label: 'التحصيل', icon: Wallet },
  { key: 'attendance', label: 'الحضور وساعات العمل', icon: CalendarClock },
  { key: 'tasks', label: 'المهام', icon: ListChecks },
  { key: 'profit', label: 'الأرباح', icon: TrendingUp },
  { key: 'expenses', label: 'المصروفات', icon: Receipt },
  { key: 'payables', label: 'مستحقاتي', icon: HandCoins },
  { key: 'reports', label: 'التقارير', icon: FileText },
  { key: 'audit-logs', label: 'سجل التدقيق', icon: ShieldCheck },
  { key: 'users-roles', label: 'المستخدمون والصلاحيات', icon: Users },
  { key: 'settings', label: 'الإعدادات', icon: Settings },
]
const groups: { id: string; label: string; keys: string[] }[] = [
  { id: 'ops', label: 'التشغيل', keys: ['sessions', 'devices', 'sales', 'debts', 'special-prices'] },
  { id: 'stock', label: 'المنتجات والمخزون', keys: ['products', 'ingredients', 'catalog', 'inventory', 'suppliers'] },
  { id: 'money', label: 'المالية والتقارير', keys: ['shifts', 'cash-reconciliation', 'collections', 'profit', 'expenses', 'payables', 'reports', 'analytics'] },
  { id: 'people', label: 'الأفراد', keys: ['employees', 'workers', 'attendance', 'tasks', 'users-roles'] },
  { id: 'system', label: 'النظام', keys: ['audit-logs', 'settings'] },
]
/** The role is shown in Arabic: the sidebar never prints "Admin" under an Arabic name (4 Dec 2026). */
const ROLE_AR: Record<string, string> = { Admin: 'مدير', Staff: 'موظف', Cashier: 'كاشير' }
const roleLabel = (roles?: string[] | null) => (roles && roles.length ? roles.map((r) => ROLE_AR[r] ?? r).join('، ') : 'موظف')

const itemByKey = Object.fromEntries(items.map((i) => [i.key, i]))
const adminTabPages = items.map((i) => ({ href: i.key === 'overview' ? '/admin' : `/admin/${i.key}`, label: i.label }))
const titles: Record<string, string> = { overview: 'لوحة الإدارة', analytics: 'التحليلات', sessions: 'الجلسات', devices: 'الأجهزة', products: 'المنتجات', catalog: 'الأقسام والخامات', ingredients: 'الخامات', inventory: 'المخزون', suppliers: 'الموردون', sales: 'المبيعات والفواتير', debts: 'الديون', 'special-prices': 'الأسعار الخاصة', workers: 'العاملون والمسحوبات', employees: 'الموظفون', shifts: 'الشيفتات', 'cash-reconciliation': 'مطابقة الخزينة', collections: 'التحصيل', attendance: 'الحضور وساعات العمل', tasks: 'المهام', profit: 'الأرباح', expenses: 'المصروفات', payables: 'مستحقاتي', reports: 'التقارير', 'audit-logs': 'سجل التدقيق', 'users-roles': 'المستخدمون والصلاحيات', settings: 'الإعدادات' }

type AdminPreferences = { dark: boolean; digits: DigitMode; timezone: string }

function readAdminPreferences(): AdminPreferences {
  const defaults: AdminPreferences = { dark: false, digits: 'western', timezone: 'Africa/Cairo' }
  if (typeof window === 'undefined') return defaults
  try {
    const digits = window.localStorage.getItem('ghost-admin-digits')
    // The display timezone is fixed to Cairo; any value stored by an older version is ignored.
    return {
      dark: false, // the theme itself lives in ThemeProvider ('ghost-theme'); light unless the user chose dark
      digits: digits === 'arabic' || digits === 'western' ? digits : defaults.digits,
      timezone: defaults.timezone,
    }
  } catch {
    return defaults
  }
}

export function AdminShell({ section = 'overview', deviceId, recordId }: { section?: string; deviceId?: string; recordId?: string }) {
  const { token, restoring, user, logout: endSession } = useAdminAuth()
  const router = useRouter()
  const [menuOpen, setMenuOpen] = useState(false)
  const activeGroup = groups.find((g) => g.keys.includes(section))?.id
  const [openGroups, setOpenGroups] = useState<string[]>([])
  const [collapsed, setCollapsed] = useState(false)
  const [initialPreferences] = useState(readAdminPreferences)
  const { isDark: dark, setTheme } = useTheme()
  const [digits, setDigits] = useState<DigitMode>(initialPreferences.digits)
  const [timezone, setTimezone] = useState(initialPreferences.timezone)
  const title = useMemo(() => titles[section] ?? 'لوحة الإدارة', [section])
  useEffect(() => { if (!token && !restoring) router.replace('/admin/login') }, [token, restoring, router])
  const [stuck, setStuck] = useState(false)
  useEffect(() => { if (user && !user.roles.includes('Admin')) { if (redirectAllowed('to-staff')) router.replace('/'); else window.setTimeout(() => setStuck(true), 0) } }, [user, router])
  useEffect(() => {
    document.documentElement.classList.toggle('admin-theme-dark', dark)
    return () => document.documentElement.classList.remove('admin-theme-dark')
  }, [dark])
  if (stuck) return <main className="admin-boot" dir="rtl"><p>تعذر تحديد نوع حسابك على هذا الجهاز. سجّل الخروج ثم ادخل من جديد.</p><button type="button" onClick={() => { void endSession().then(() => router.replace('/admin/login')) }}>تسجيل الخروج</button></main>
  if (!token) return <main className="admin-boot" aria-live="polite">جارٍ التحقق من جلسة الإدارة…</main>
  if (user && !user.roles.includes('Admin')) return <main className="admin-boot" aria-live="polite" dir="rtl">جارٍ التحويل…</main>
  const changeTheme = (nextDark: boolean) => {
    setTheme(nextDark ? 'dark' : 'light')
  }
  const navLink = ({ key, label, icon: Icon }: (typeof items)[number]) => <Link key={key} href={key === 'overview' ? '/admin' : `/admin/${key}`} aria-label={collapsed ? label : undefined} title={collapsed ? label : undefined} aria-current={section === key ? 'page' : undefined} className={`admin-nav-link ${section === key ? 'is-active' : ''}`} onClick={() => setMenuOpen(false)}><Icon aria-hidden="true" /><span>{label}</span></Link>
  const logout = () => { void endSession().then(() => router.replace('/admin/login')) }
  return <main className={`admin-v2 ${collapsed ? 'is-collapsed' : ''}`} dir="rtl">
    {menuOpen && <button className="admin-scrim" aria-label="إغلاق القائمة" onClick={() => setMenuOpen(false)} />}
    <aside className={`admin-sidebar ${menuOpen ? 'is-open' : ''} ${collapsed ? 'is-collapsed' : ''}`}>
      <div className="admin-brand"><span className="admin-brand-mark"><GhostMark size={22} /></span><span><strong>GHOST</strong><small>مركز الإدارة</small></span><button className="admin-icon-button admin-mobile-close" aria-label="إغلاق القائمة" onClick={() => setMenuOpen(false)}><X /></button></div>
      <nav className="admin-nav" aria-label="تنقل الإدارة">
        {navLink(itemByKey.overview)}
        {groups.map((g) => {
          const open = collapsed || g.id === activeGroup || openGroups.includes(g.id)
          return <div key={g.id} className={`admin-nav-group ${open ? 'is-open' : ''}`}>
            {!collapsed && <button type="button" className="admin-nav-group-head" aria-expanded={open} onClick={() => setOpenGroups((cur) => (cur.includes(g.id) ? cur.filter((x) => x !== g.id) : [...cur, g.id]))} data-group={g.id}><span>{g.label}</span><ChevronLeft aria-hidden="true" /></button>}
            {open && <div className="admin-nav-group-body">{g.keys.map((k) => navLink(itemByKey[k]))}</div>}
          </div>
        })}
      </nav>
      <div className="admin-sidebar-bottom"><div className="admin-account"><span className="admin-avatar">{user?.fullName?.slice(0, 1) || 'م'}</span><span><strong>{user?.fullName || user?.username}</strong><small>{roleLabel(user?.roles)}</small></span></div><button className="admin-logout" aria-label="تسجيل الخروج" onClick={logout}><LogOut /><span>تسجيل الخروج</span></button></div><p className="admin-sidebar-credit">تطوير يوسف القاضي</p>
    </aside>
    <section className="admin-main-column">
      <GhostBackdrop />
      <AdminTabs current={section === 'overview' ? '/admin' : `/admin/${section}`} label={title} pages={adminTabPages} />
      <header className="admin-topbar"><button className="admin-icon-button admin-menu-open" aria-label="فتح القائمة" onClick={() => setMenuOpen(true)}><Menu /></button><button className="admin-icon-button admin-sidebar-collapse" aria-label={collapsed ? 'توسيع القائمة الجانبية' : 'طي القائمة الجانبية'} aria-expanded={!collapsed} onClick={() => setCollapsed((value) => !value)}>{collapsed ? <PanelRightOpen /> : <PanelRightClose />}</button><div className="admin-crumb"><span>GHOST</span><ChevronLeft /><strong>{title}</strong></div><div className="admin-top-actions"><span className="admin-api-state">مساحة الإدارة</span><AdminBell token={token} digits={digits} /><button className="admin-icon-button" onClick={() => changeTheme(!dark)} aria-label={dark ? 'تفعيل الوضع الفاتح' : 'تفعيل الوضع الداكن'}>{dark ? <Sun /> : <Moon />}</button></div></header>
      <AdminSectionView section={section} token={token} deviceId={deviceId} recordId={recordId} digits={digits} timezone={timezone} dark={dark} onThemeChanged={changeTheme} onPreferencesSaved={(preferences) => { setDigits(preferences.digits); setTimezone(preferences.timezone) }} />
      
    </section>
  </main>
}
