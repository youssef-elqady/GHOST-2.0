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
import { AdminUsers } from '@/components/admin-users'
import { AdminInventory, AdminProducts } from '@/components/admin-products'
import { AdminAnalytics, AdminEmployees, AdminReports } from '@/components/admin-reports'
import { AdminSupplierDetail, AdminSuppliers } from '@/components/admin-suppliers'
import { AdminProfit } from '@/components/admin-profit'
import { slugToSupplierName } from '@/lib/api-suppliers'
import { AdminSaleDetail, AdminSaleList } from '@/components/admin-sales'
import { AdminOverviewLive } from '@/components/admin-overview-live'
import { AdminSettings } from '@/components/admin-settings'
import type { DigitMode } from '@/lib/admin-format'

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
    case 'overview': return <><div className="admin-page-content" style={{ paddingBottom: 0 }}><AdminBusinessDay token={token} /></div><AdminOverviewLive {...common} /><AdminOutageReview token={token} /><AdminIntakeReport token={token} /></>
    case 'devices': return <div className="admin-page-content"><PageHeader title="الأجهزة" description="الأجهزة وأسعارها." /><AdminDeviceManager token={token} deviceId={props.deviceId} /></div>
    case 'shifts': return recordId ? <AdminShiftDetail {...common} shiftId={recordId} /> : <AdminShiftList {...common} mode="shifts" />
    case 'cash-reconciliation': return <AdminShiftList {...common} mode="cash" />
    case 'sessions': return recordId ? <AdminSessionDetail {...common} sessionId={recordId} /> : <AdminSessionList {...common} />
    case 'sales': return recordId ? <AdminSaleDetail {...common} saleId={recordId} /> : <AdminSaleList {...common} />
    case 'products': return <AdminProducts {...common} />
    case 'inventory': return <AdminInventory {...common} />
    case 'suppliers': return recordId ? <AdminSupplierDetail {...common} name={slugToSupplierName(recordId)} /> : <AdminSuppliers {...common} />
    case 'profit': return <AdminProfit {...common} />
    case 'reports': return <AdminReports {...common} />
    case 'employees': return <AdminEmployees {...common} />
    case 'analytics': return <AdminAnalytics {...common} />
    case 'attendance': return <AdminAttendance {...common} />
    case 'audit-logs': return <AdminAuditLogs {...common} />
    case 'users-roles': return <AdminUsers {...common} />
    case 'settings': return <AdminSettings {...common} dark={props.dark} onThemeChanged={props.onThemeChanged} onPreferencesSaved={props.onPreferencesSaved} />
    default: return <div className="admin-page-content"><PageHeader title="الصفحة غير موجودة" description="هذا المسار غير متاح داخل لوحة الإدارة." /><Link href="/admin" className="admin-back-link"><ArrowLeft aria-hidden="true" />العودة إلى لوحة الإدارة</Link></div>
  }
}
