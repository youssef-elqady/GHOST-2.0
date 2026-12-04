'use client'

import Link from 'next/link'
import { ArrowLeft } from 'lucide-react'
import { PageHeader } from '@/components/ui/page-header'
import { AdminOutageReview } from '@/components/admin-outage-review'
import { AdminBusinessDay } from '@/components/admin-business-day'
import { AdminIntakeReport } from '@/components/admin-intake-report'
import { AdminDeviceManager } from '@/components/admin-device-manager'
import { AdminShiftDetail, AdminShiftList } from '@/components/admin-shifts'
import { AdminSessionDetail, AdminSessionList } from '@/components/admin-sessions'
import { AdminAuditLogs } from '@/components/admin-audit'
import { AdminAttendance } from '@/components/admin-attendance'
import { AdminTasks } from '@/components/admin-tasks'
import { AdminUsers } from '@/components/admin-users'
import { AdminInventory, AdminProducts } from '@/components/admin-products'
import { AdminDebts } from '@/components/admin-debts'
import { AdminDebtDetail } from '@/components/admin-debt-detail'
import { AdminCatalog } from '@/components/admin-catalog'
import { AdminIngredients } from '@/components/admin-ingredients'
import { AdminIngredientLedger } from '@/components/admin-ingredient-ledger'
import { AdminSpecialPrices } from '@/components/admin-special-prices'
import { AdminWorkers } from '@/components/admin-workers'
import { AdminSupplierDetail, AdminSuppliers } from '@/components/admin-suppliers'
import { AdminProfit } from '@/components/admin-profit'
import { AdminCollections } from '@/components/admin-collections'
import { AdminExpenses } from '@/components/admin-expenses'
import { slugToSupplierName } from '@/lib/api-suppliers'
import { AdminSaleDetail, AdminSaleList } from '@/components/admin-sales'
import { AdminSettings } from '@/components/admin-settings'
import dynamic from 'next/dynamic'
import type { DigitMode } from '@/lib/admin-format'

// The chart library is only loaded on screens that draw charts, not on every admin page.
const loading = () => <p aria-live="polite">جارٍ التحميل…</p>
const AdminOverviewLive = dynamic(() => import('@/components/admin-overview-live').then((m) => m.AdminOverviewLive), { ssr: false, loading })
const AdminAnalytics = dynamic(() => import('@/components/admin-reports').then((m) => m.AdminAnalytics), { ssr: false, loading })
const AdminEmployees = dynamic(() => import('@/components/admin-reports').then((m) => m.AdminEmployees), { ssr: false, loading })
const AdminReports = dynamic(() => import('@/components/admin-reports').then((m) => m.AdminReports), { ssr: false, loading })

type SectionProps = {
  section: string
  token: string
  deviceId?: string
  recordId?: string
  digits: DigitMode
  timezone: string
  dark: boolean
  onThemeChanged: (dark: boolean) => void
  onPreferencesSaved: (preferences: { digits: DigitMode; timezone: string }) => void
}

export function AdminSectionView(props: SectionProps) {
  const { section, token, recordId, digits, timezone } = props
  const common = { token, digits, timezone }
  switch (section) {
    case 'overview': return <><div className="admin-page-content" style={{ paddingBottom: 0 }}><AdminBusinessDay token={token} /></div><div className="admin-page-content" style={{ paddingBottom: 0, paddingTop: 0 }}><AdminOutageReview token={token} timezone={timezone} /></div><AdminOverviewLive {...common} /><AdminIntakeReport token={token} /></>
    case 'devices': return <div className="admin-page-content"><PageHeader title="الأجهزة" description="الأجهزة وأسعارها." /><AdminDeviceManager token={token} deviceId={props.deviceId} /></div>
    case 'shifts': return recordId ? <AdminShiftDetail {...common} shiftId={recordId} /> : <AdminShiftList {...common} mode="shifts" />
    case 'cash-reconciliation': return <AdminShiftList {...common} mode="cash" />
    case 'sessions': return recordId ? <AdminSessionDetail {...common} sessionId={recordId} /> : <><div className="admin-page-content" style={{ paddingBottom: 0 }}><AdminOutageReview token={token} timezone={timezone} /></div><AdminSessionList {...common} /></>
    case 'sales': return recordId ? <AdminSaleDetail {...common} saleId={recordId} /> : <AdminSaleList {...common} />
    case 'debts': return recordId ? <AdminDebtDetail {...common} debtId={recordId} /> : <AdminDebts {...common} />
    case 'catalog': return <AdminCatalog {...common} />
    case 'ingredients': return recordId ? <AdminIngredientLedger {...common} ingredientId={recordId} /> : <AdminIngredients {...common} />
    case 'special-prices': return <AdminSpecialPrices {...common} />
    case 'workers': return <AdminWorkers {...common} />
    case 'products': return <AdminProducts {...common} />
    case 'inventory': return <AdminInventory {...common} />
    case 'suppliers': return recordId ? <AdminSupplierDetail {...common} name={slugToSupplierName(recordId)} /> : <AdminSuppliers {...common} />
    case 'collections': return <AdminCollections {...common} />
    case 'profit': return <AdminProfit {...common} />
    case 'expenses': return <AdminExpenses {...common} />
    case 'reports': return <AdminReports {...common} />
    case 'employees': return <AdminEmployees {...common} />
    case 'analytics': return <AdminAnalytics {...common} />
    case 'attendance': return <AdminAttendance {...common} />
    case 'tasks': return <AdminTasks {...common} />
    case 'audit-logs': return <AdminAuditLogs {...common} />
    case 'users-roles': return <AdminUsers {...common} />
    case 'settings': return <AdminSettings {...common} dark={props.dark} onThemeChanged={props.onThemeChanged} onPreferencesSaved={props.onPreferencesSaved} />
    default: return <div className="admin-page-content"><PageHeader title="الصفحة غير موجودة" description="هذا المسار غير متاح داخل لوحة الإدارة." /><Link href="/admin" className="admin-back-link"><ArrowLeft aria-hidden="true" />العودة إلى لوحة الإدارة</Link></div>
  }
}
