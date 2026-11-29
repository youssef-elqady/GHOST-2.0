'use client'

import Link from 'next/link'
import { useMemo, useState } from 'react'
import { PageHeader } from '@/components/ui/page-header'
import { Status, useLoad, when } from '@/components/admin-common'
import { formatCurrency, formatDigits, type DigitMode } from '@/lib/admin-format'
import { listUsers, type ApiPaged, type ApiUser } from '@/lib/ghost-api'
import {
  getAttendanceShifts,
  getAttendanceStaff,
  getAttendanceTimeline,
  type AttendanceEvent,
  type AttendanceKindFilter,
  type ShiftAttendance,
  type StaffAttendance,
} from '@/lib/api-attendance'
import styles from '@/components/admin-attendance.module.css'

const PAGE_SIZE = 50

type Props = { token: string; digits: DigitMode; timezone: string }
type Tab = 'timeline' | 'staff' | 'shifts'

const kindLabels: Record<string, string> = {
  login: 'تسجيل دخول',
  logout: 'تسجيل خروج',
  'shift-open': 'فتح شيفت',
  'shift-close': 'إغلاق شيفت',
  sale: 'فاتورة مدفوعة',
  refund: 'مرتجع',
  print: 'طباعة فاتورة',
  change: 'تغيير مسجل',
}

/** Friendly Arabic names for the changes an admin asks about most; anything else stays a generic recorded change. */
const changeLabels: Record<string, string> = {
  'Setting.Changed': 'تغيير إعداد',
  'Product.PriceChanged': 'تغيير سعر منتج',
  'Product.Created': 'إضافة منتج',
  'Product.Enabled': 'تفعيل منتج',
  'Product.Disabled': 'إيقاف منتج',
  'Product.BarcodeGenerated': 'توليد باركود',
  'Stock.Received': 'توريد مخزون',
  'Stock.IntakeCorrected': 'تصحيح توريد',
  'StockReceipt.Approved': 'اعتماد توريد',
  'StockReceipt.Rejected': 'رفض توريد',
  'Stocktake.Started': 'بدء جرد',
  'Stocktake.Approved': 'اعتماد جرد',
  'Stocktake.Rejected': 'رفض جرد',
  'Session.Started': 'بدء جلسة',
  'Session.Paused': 'إيقاف جلسة',
  'Session.Resumed': 'استئناف جلسة',
  'Session.Completed': 'إنهاء جلسة',
  'Session.Transferred': 'نقل جلسة',
  'Session.Cancelled': 'إلغاء جلسة',
  'User.Created': 'إنشاء مستخدم',
  'User.Activated': 'تفعيل مستخدم',
  'User.Deactivated': 'إيقاف مستخدم',
  'User.PasswordReset': 'إعادة تعيين كلمة مرور',
  'Backup.Created': 'نسخة احتياطية',
  'Backup.Failed': 'فشل نسخة احتياطية',
}

const eventLabel = (event: AttendanceEvent) =>
  event.kind === 'change'
    ? (changeLabels[event.action] ?? kindLabels.change)
    : (kindLabels[event.kind] ?? kindLabels.change)

const linkLabel = (event: AttendanceEvent) =>
  event.kind === 'shift-open' ? 'فتح الشيفت'
    : event.kind === 'shift-close' ? 'تفاصيل الشيفت'
      : event.invoiceNumber ? 'فتح الفاتورة' : 'فتح السجل'

const kindFilters: { value: AttendanceKindFilter; label: string }[] = [
  { value: 'all', label: 'كل الأحداث' },
  { value: 'auth', label: 'الدخول والخروج' },
  { value: 'shift', label: 'الشيفتات' },
  { value: 'sale', label: 'المبيعات' },
  { value: 'change', label: 'تغييرات أخرى' },
]

const isoDay = (date: Date) => date.toISOString().slice(0, 10)
const shiftDay = (day: string, days: number) => isoDay(new Date(Date.parse(`${day}T00:00:00Z`) + days * 86_400_000))

/** Today's calendar date in the shop's timezone, not the browser's. */
function todayInZone(timeZone: string) {
  return new Intl.DateTimeFormat('en-CA', { timeZone, year: 'numeric', month: '2-digit', day: '2-digit' }).format(new Date())
}

/** The UTC instant at which the shop's clock reads 00:00 on that date. */
function startOfDay(day: string, timeZone: string) {
  const offsetMinutes = (date: Date) => {
    const parts = new Intl.DateTimeFormat('en-US', {
      timeZone, hour12: false, year: 'numeric', month: '2-digit', day: '2-digit', hour: '2-digit', minute: '2-digit', second: '2-digit',
    }).formatToParts(date)
    const read = (type: string) => Number(parts.find((part) => part.type === type)?.value ?? '0')
    const asUtc = Date.UTC(read('year'), read('month') - 1, read('day'), read('hour') % 24, read('minute'), read('second'))
    return (asUtc - Math.floor(date.getTime() / 1000) * 1000) / 60_000
  }
  const guess = new Date(`${day}T00:00:00Z`)
  const first = new Date(guess.getTime() - offsetMinutes(guess) * 60_000)
  return new Date(guess.getTime() - offsetMinutes(first) * 60_000)
}

/** A half-open range covering the last `days` days ending on `day`, on the shop's clock. */
function rangeFor(day: string, days: number, timeZone: string) {
  return {
    from: startOfDay(shiftDay(day, -(days - 1)), timeZone).toISOString(),
    to: startOfDay(shiftDay(day, 1), timeZone).toISOString(),
  }
}

/**
 * Attendance and shift timeline (admin). Read only: everything shown was already recorded by the audit trail,
 * the shifts and the sales. Filters by day and by staff; nothing here changes money or data.
 */
export function AdminAttendance({ token, digits, timezone }: Props) {
  const [day, setDay] = useState(() => todayInZone(timezone))
  const [days, setDays] = useState(1)
  const [staffUserId, setStaffUserId] = useState('')
  const [kind, setKind] = useState<AttendanceKindFilter>('all')
  const [tab, setTab] = useState<Tab>('timeline')
  const [page, setPage] = useState(1)
  const [openRow, setOpenRow] = useState<string | null>(null)

  const range = useMemo(() => rangeFor(day, days, timezone), [day, days, timezone])

  const state = useLoad<{
    timeline: ApiPaged<AttendanceEvent>
    staff: StaffAttendance[]
    shifts: ShiftAttendance[]
    users: ApiUser[]
  }>(async () => {
    const [timeline, staff, shifts, users] = await Promise.all([
      getAttendanceTimeline(token, { ...range, staffUserId: staffUserId || undefined, kind, page, pageSize: PAGE_SIZE }),
      getAttendanceStaff(token, range),
      getAttendanceShifts(token, { ...range, staffUserId: staffUserId || undefined }),
      listUsers(token, { pageSize: 100 }),
    ])
    return { timeline, staff, shifts, users: users.items }
  }, [token, range, staffUserId, kind, page])

  const timeline = state.data?.timeline
  const staffRows = state.data?.staff ?? []
  const shiftRows = state.data?.shifts ?? []
  const staffOptions = useMemo(
    () => (state.data?.users ?? []).filter((user) => user.isActive),
    [state.data?.users],
  )
  const pages = timeline ? Math.max(1, Math.ceil(timeline.totalCount / timeline.pageSize)) : 1

  const totals = useMemo(() => ({
    people: staffRows.length,
    logins: staffRows.reduce((sum, row) => sum + row.logins, 0),
    shifts: staffRows.reduce((sum, row) => sum + row.shiftsOpened, 0),
    sales: staffRows.reduce((sum, row) => sum + row.salesTotal, 0),
  }), [staffRows])

  const resetTo = (nextDay: string, nextDays: number) => {
    setDay(nextDay)
    setDays(nextDays)
    setPage(1)
  }

  const pickStaff = (value: string) => { setStaffUserId(value); setPage(1) }
  const pickKind = (value: AttendanceKindFilter) => { setKind(value); setPage(1) }

  return <div className="admin-page-content" data-testid="attendance-page">
    <PageHeader
      title="الحضور والشيفتات"
      description="مين دخل، إمتى فتح شيفت، مين حاسب، وإمتى خرج. كله من سجل التدقيق المسجل وقت الحدث."
    />

    <div className={styles.controls}>
      <label className={styles.field}>اليوم
        <input type="date" value={day} aria-label="اليوم" onChange={(event) => resetTo(event.target.value || todayInZone(timezone), days)} />
      </label>
      <div className={styles.quick} role="group" aria-label="فترات سريعة">
        <button type="button" className={day === todayInZone(timezone) && days === 1 ? styles.quickActive : undefined} onClick={() => resetTo(todayInZone(timezone), 1)}>اليوم</button>
        <button type="button" className={days === 1 && day === shiftDay(todayInZone(timezone), -1) ? styles.quickActive : undefined} onClick={() => resetTo(shiftDay(todayInZone(timezone), -1), 1)}>أمس</button>
        <button type="button" className={days === 7 ? styles.quickActive : undefined} onClick={() => resetTo(todayInZone(timezone), 7)}>آخر ٧ أيام</button>
      </div>
      <label className={styles.field}>الموظف
        <select value={staffUserId} aria-label="الموظف" onChange={(event) => pickStaff(event.target.value)}>
          <option value="">كل الموظفين</option>
          {staffOptions.map((user) => <option key={user.id} value={user.id}>{user.fullName || user.userName}</option>)}
        </select>
      </label>
      <span className={styles.range}>{when(range.from, timezone)} ← {when(range.to, timezone)}</span>
    </div>

    <div className={styles.stats} data-testid="attendance-stats">
      <div><span>موظفون في الفترة</span><strong className="admin-mono">{formatDigits(totals.people, digits)}</strong></div>
      <div><span>تسجيلات دخول</span><strong className="admin-mono">{formatDigits(totals.logins, digits)}</strong></div>
      <div><span>شيفتات مفتوحة</span><strong className="admin-mono">{formatDigits(totals.shifts, digits)}</strong></div>
      <div><span>مبيعات الفترة</span><strong className="admin-mono">{formatCurrency(totals.sales, digits)}</strong></div>
    </div>

    <Status loading={state.loading} error={state.error} />

    {!state.loading && !state.error && <>
      <div className={styles.tabs} role="tablist" aria-label="طريقة العرض">
        <button type="button" role="tab" aria-selected={tab === 'timeline'} className={tab === 'timeline' ? styles.tabActive : undefined} onClick={() => setTab('timeline')}>الخط الزمني</button>
        <button type="button" role="tab" aria-selected={tab === 'staff'} className={tab === 'staff' ? styles.tabActive : undefined} onClick={() => setTab('staff')}>حسب الموظف</button>
        <button type="button" role="tab" aria-selected={tab === 'shifts'} className={tab === 'shifts' ? styles.tabActive : undefined} onClick={() => setTab('shifts')}>حسب الشيفت</button>
      </div>

      {tab === 'timeline' && <>
        <label className={`${styles.field} ${styles.filter}`}>نوع الحدث
          <select value={kind} aria-label="نوع الحدث" onChange={(event) => pickKind(event.target.value as AttendanceKindFilter)}>
            {kindFilters.map((option) => <option key={option.value} value={option.value}>{option.label}</option>)}
          </select>
        </label>
        {timeline && timeline.items.length === 0 && <p>لا توجد أحداث في هذه الفترة.</p>}
        {timeline && timeline.items.length > 0 && <div className="admin-table-scroll"><table className="admin-data-table" data-testid="attendance-timeline">
          <thead><tr><th scope="col">الوقت</th><th scope="col">الموظف</th><th scope="col">الحدث</th><th scope="col">التفاصيل</th><th scope="col" aria-label="إجراءات" /></tr></thead>
          <tbody>{timeline.items.map((event) => <EventRow key={event.id} event={event} digits={digits} timezone={timezone}
            open={openRow === event.id} onToggle={() => setOpenRow(openRow === event.id ? null : event.id)} />)}</tbody>
        </table></div>}
        {timeline && timeline.totalCount > 0 && <nav aria-label="الصفحات" className={styles.pager}>
          <button type="button" disabled={page <= 1} onClick={() => setPage(page - 1)}>السابق</button>
          <span>{formatDigits(`${page} / ${pages}`, digits)}</span>
          <button type="button" disabled={page >= pages} onClick={() => setPage(page + 1)}>التالي</button>
        </nav>}
      </>}

      {tab === 'staff' && (staffRows.length === 0
        ? <p>لا يوجد حضور مسجل في هذه الفترة.</p>
        : <div className="admin-table-scroll"><table className="admin-data-table" data-testid="attendance-staff">
          <thead><tr><th scope="col">الموظف</th><th scope="col">دخول</th><th scope="col">أول دخول</th><th scope="col">آخر خروج</th><th scope="col">شيفتات فتح</th><th scope="col">شيفتات إغلاق</th><th scope="col">فواتير</th><th scope="col">إجمالي المبيعات</th><th scope="col">مرتجعات</th><th scope="col">فرق الخزينة</th></tr></thead>
          <tbody>{staffRows.map((row) => <tr key={row.userId} data-testid="attendance-staff-row">
            <td>{row.userName ?? '—'}</td>
            <td className="admin-mono">{formatDigits(row.logins, digits)}</td>
            <td>{when(row.firstLoginAt, timezone)}</td>
            <td>{when(row.lastLogoutAt, timezone)}</td>
            <td className="admin-mono">{formatDigits(row.shiftsOpened, digits)}</td>
            <td className="admin-mono">{formatDigits(row.shiftsClosed, digits)}</td>
            <td className="admin-mono">{formatDigits(row.invoices, digits)}</td>
            <td className="admin-mono">{formatCurrency(row.salesTotal, digits)}</td>
            <td className="admin-mono">{row.refunds === 0 ? '—' : `${formatDigits(row.refunds, digits)} · ${formatCurrency(row.refundsTotal, digits)}`}</td>
            <td className="admin-mono">{row.cashDifference === 0 ? '—' : formatCurrency(row.cashDifference, digits)}</td>
          </tr>)}</tbody>
        </table></div>)}

      {tab === 'shifts' && (shiftRows.length === 0
        ? <p>لا توجد شيفتات في هذه الفترة.</p>
        : <div className="admin-table-scroll"><table className="admin-data-table" data-testid="attendance-shifts">
          <thead><tr><th scope="col">الموظف</th><th scope="col">الفتح</th><th scope="col">الإغلاق</th><th scope="col">الحالة</th><th scope="col">نقدية الفتح</th><th scope="col">المعدود</th><th scope="col">الفرق</th><th scope="col">فواتير</th><th scope="col">إجمالي المبيعات</th><th scope="col" aria-label="إجراءات" /></tr></thead>
          <tbody>{shiftRows.map((row) => <tr key={row.shiftId} data-testid="attendance-shift-row">
            <td>{row.staffName ?? '—'}</td>
            <td>{when(row.openedAt, timezone)}</td>
            <td>{when(row.closedAt, timezone)}</td>
            <td>{row.status === 'Open' ? 'مفتوح' : 'مغلق'}</td>
            <td className="admin-mono">{formatCurrency(row.openingCash, digits)}</td>
            <td className="admin-mono">{row.actualCash === null ? '—' : formatCurrency(row.actualCash, digits)}</td>
            <td className="admin-mono">{row.cashDifference === null ? '—' : formatCurrency(row.cashDifference, digits)}</td>
            <td className="admin-mono">{formatDigits(row.invoices, digits)}</td>
            <td className="admin-mono">{formatCurrency(row.salesTotal, digits)}</td>
            <td><Link prefetch={false} href={`/admin/shifts/${row.shiftId}`}>التفاصيل</Link></td>
          </tr>)}</tbody>
        </table></div>)}
    </>}
  </div>
}

function EventRow({ event, digits, timezone, open, onToggle }: {
  event: AttendanceEvent; digits: DigitMode; timezone: string; open: boolean; onToggle: () => void
}) {
  const target = event.kind === 'sale' || event.kind === 'refund' || event.kind === 'print'
    ? (event.entityId ? `/admin/sales/${event.entityId}` : null)
    : event.kind === 'shift-open' || event.kind === 'shift-close'
      ? (event.entityId ? `/admin/shifts/${event.entityId}` : null)
      : null

  const hasDetails = event.amount !== null || Boolean(event.note)

  return <>
    <tr>
      <td>{when(event.at, timezone)}</td>
      <td>{event.userName ?? (event.actorType === 'System' ? 'النظام' : '—')}</td>
      <td>{eventLabel(event)}</td>
      <td>
        {/* A flex row keeps the order the same on screen as in the markup; joined text mixed Arabic with numbers and flipped. */}
        <span className={styles.details}>
          {event.amount !== null && <span className="admin-mono">{formatCurrency(event.amount, digits)}</span>}
          {event.note && <span>{event.note}</span>}
          {target && <Link href={target}>{linkLabel(event)}</Link>}
          {!hasDetails && !target && <span>—</span>}
        </span>
      </td>
      <td><button type="button" onClick={onToggle} aria-expanded={open}>{open ? 'إخفاء' : 'السجل'}</button></td>
    </tr>
    {open && <tr><td colSpan={5}><pre dir="ltr" style={{ whiteSpace: 'pre-wrap', margin: 0 }}>{event.action}{event.invoiceNumber ? ` · invoice ${event.invoiceNumber}` : ''}{event.entityId ? ` · ${event.entityType} ${event.entityId}` : ` · ${event.entityType}`}</pre></td></tr>}
  </>
}
