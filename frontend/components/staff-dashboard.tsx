'use client'

import { greetingText } from '@/lib/greeting'
import { formatMoney } from '@/lib/money'
import { Drawer, DrawerMore } from '@/components/drawer'
import { Badge } from '@/components/ui/badge'
import { Button } from '@/components/ui/button'
import { Empty } from '@/components/ui/empty'
import { StaffDialog } from '@/components/staff-dialog'
import { WorkerAttendanceCard } from '@/components/worker-attendance-card'
import { showsAttendanceCard } from '@/lib/staff-attendance-placement'
import { StaffTasks } from '@/components/staff-tasks'
import { GhostMark } from '@/components/ghost-mark'
import { useEffect, useMemo, useState } from 'react'
import { CustomerPicker } from '@/components/customer-picker'
import { StaffDebts } from '@/components/staff-debts'
import { StaffDrinks } from '@/components/staff-drinks'
import { StaffWorkerWithdrawals } from '@/components/staff-worker-withdrawals'
import type { Customer } from '@/lib/api-v2'
import { SessionAlarmHost, registerAlarm } from '@/components/session-alarm-host'
import { SessionEndWarning } from '@/components/session-end-warning'
import { dismissWarning, dueWarnings, loadDismissals, saveDismissals, type WarningDismissals } from '@/lib/session-warning'
import { parseAlarmMinutes } from '@/lib/session-alarm'
import { getCurrentShift, getDevices, listSales, listSessions, startSession, type ApiDevice, type ApiSessionSummary, type ApiShift } from '@/lib/ghost-api'
import { categoryLabel, itemDescriptionLabel } from '@/lib/labels'
import { LiveTimer } from '@/components/session-live'
import { StaffPos } from '@/components/staff-pos'
import { SessionControls } from '@/components/staff-session-controls'
import { InvoicesPanel } from '@/components/invoices-panel'
import { StaffIntake } from '@/components/staff-intake'
import { StaffShiftView } from '@/components/staff-shift'
import { ThemeToggle } from '@/components/theme-toggle'
import { formatClock, formatDay, formatDayTime, VENUE_TZ } from '@/lib/dates'
import {
  ArrowLeftRight,
  ChevronLeft,
  ClipboardCheck,
  Clock3,
  Gamepad2,
  History,
  Plus,
  LayoutGrid,
  LogOut,
  Menu,
  MoreHorizontal,
  ShieldCheck,
  Users,
  WalletCards,
  X,
  Zap,
  Banknote,
  Receipt,
} from 'lucide-react'

type Device = { id: string; name: string; type: string; room: string; status: 'available' | 'playing' | 'maintenance'; rates?: ApiDevice['rates']; apiStatus?: string; duration?: string; game?: string; price?: string }

/** Exact label from the backend state. Paused keeps the playing behaviour (session controls); Reserved and Offline are not openable. */
function deviceLabel(d: Pick<Device, 'status' | 'apiStatus'>) {
  const api = (d.apiStatus ?? '').toLowerCase()
  if (api === 'paused') return 'متوقفة مؤقتًا'
  if (api === 'reserved') return 'محجوز'
  if (api === 'offline') return 'غير متصل'
  return d.status === 'available' ? 'متاح' : d.status === 'playing' ? 'قيد التشغيل' : 'صيانة'
}

function mapApiDevice(device: ApiDevice): Device {
  const status = device.status.toLowerCase()
  const uiStatus: Device['status'] =
    status === 'available' ? 'available' :
    ['running', 'paused'].includes(status) ? 'playing' : 'maintenance'

  return {
    id: device.id,
    name: device.name,
    type: categoryLabel(device.category),
    room: 'الأجهزة المسجلة',
    status: uiStatus,
    rates: device.rates,
    apiStatus: device.status,
  }
}

/** The staff history shows only the latest operations (sales and sessions mixed). There is no full history page. */
const HISTORY_LIMIT = 20
const devicesCount = (n: number) => n === 1 ? 'جهاز واحد' : n === 2 ? 'جهازان' : n <= 10 ? `${n} أجهزة` : `${n} جهازًا`

export function StaffDashboard({ token, userId, userName, welcomeName = null, isAdmin = false, onLogout }: { token: string; userId: string; userName: string; welcomeName?: string | null; isAdmin?: boolean; onLogout: () => void }) {
  const [devices, setDevices] = useState<Device[]>([])
  const [devicesLoading, setDevicesLoading] = useState(true)
  const [devicesError, setDevicesError] = useState<string | null>(null)
  const [activeNav, setActiveNav] = useState('overview')
  const [billSession, setBillSession] = useState<string | null>(null)
  const [selectedDevice, setSelectedDevice] = useState<Device | null>(null)
  // A session the staff opened a panel on keeps that panel until they dismiss it, even after the server closes it at
  // its limit (6 Dec 2026): the bill button must not vanish under their hand at the next 45-second refresh, when the
  // completed session leaves the active list.
  const [panelSessionId, setPanelSessionId] = useState<string | null>(null)
  const closeDevicePanel = () => { setSelectedDevice(null); setPanelSessionId(null) }
  const [mode, setMode] = useState<'single' | 'multi' | 'movie'>('single')
  const [mobileNav, setMobileNav] = useState(false)
  const [shift, setShift] = useState<ApiShift | null>(null)
  const [activeSessions, setActiveSessions] = useState<(ApiSessionSummary & { billableAsOf?: number })[]>([])
  const [alarmMin, setAlarmMin] = useState('')
  const [sessionsKnown, setSessionsKnown] = useState(false)
  const [warnNow, setWarnNow] = useState(() => Date.now())
  const [dismissals, setDismissals] = useState<WarningDismissals>(() => (typeof window === 'undefined' ? {} : loadDismissals(window.localStorage)))
  const [specialOn, setSpecialOn] = useState(false)
  const [specialCustomer, setSpecialCustomer] = useState<Customer | null>(null)
  const [refreshKey, setRefreshKey] = useState(0)
  const [startBusy, setStartBusy] = useState(false)
  const [startError, setStartError] = useState('')
  const [shiftError, setShiftError] = useState(false)
  const refresh = () => setRefreshKey((key) => key + 1)

  useEffect(() => {
    let cancelled = false
    Promise.all([getCurrentShift(token), listSessions(token, { status: 'Active', pageSize: 100 })])
      .then(([currentShift, sessions]) => { if (!cancelled) { setShift(currentShift); const readAt = Date.now(); setActiveSessions(sessions.items.map((item) => ({ ...item, billableAsOf: readAt }))); setSessionsKnown(true); setShiftError(false) } })
      .catch(() => { if (!cancelled) setShiftError(true) })
    return () => { cancelled = true }
  }, [token, refreshKey])

  // The five-minute warning ticks every second on the client, so it appears exactly five minutes before the end even
  // though the session list itself refreshes rarely.
  useEffect(() => {
    const t = setInterval(() => setWarnNow(Date.now()), 1000)
    return () => clearInterval(t)
  }, [])

  // The screen keeps itself current while it is on screen: a session started on another device shows up without a manual reload.
  useEffect(() => {
    const t = setInterval(() => { if (document.visibilityState === 'visible') setRefreshKey((key) => key + 1) }, 45_000)
    return () => clearInterval(t)
  }, [])

  useEffect(() => {
    let cancelled = false

    getDevices(token)
      .then((items) => {
        if (cancelled) return
        setDevices(items.filter((item) => item.isActive).map(mapApiDevice))
        setDevicesError(null)
      })
      .catch((error: unknown) => {
        if (cancelled) return
        setDevicesError(error instanceof Error ? error.message : 'تعذر تحميل الأجهزة.')
      })
      .finally(() => {
        if (!cancelled) setDevicesLoading(false)
      })

    return () => {
      cancelled = true
    }
  }, [token, refreshKey])

  async function startNow() {
    if (!selectedDevice || !shift || startBusy) return
    setStartBusy(true)
    setStartError('')
    try {
      const planned = parseAlarmMinutes(alarmMin)
      const timeLimit = planned !== null && planned >= 5 && planned <= 720 ? planned : undefined
      const started = await startSession(token, shift.id, selectedDevice.id, mode === 'single' ? 'Single' : mode === 'movie' ? 'Movie' : 'Multi', specialOn && specialCustomer ? specialCustomer.id : undefined, timeLimit)
      if (planned && started?.sessionId) registerAlarm(started.sessionId, planned, selectedDevice.name)
      setAlarmMin(''); setSpecialOn(false); setSpecialCustomer(null)
      closeDevicePanel()
      refresh()
    } catch (reason) {
      setStartError(reason instanceof Error ? reason.message : 'تعذر بدء الجلسة.')
    } finally {
      setStartBusy(false)
    }
  }

  const grouped = useMemo(() => {
    return devices.reduce<Record<string, Device[]>>((acc, device) => {
      acc[device.room] = [...(acc[device.room] || []), device]
      return acc
    }, {})
  }, [devices])

  const navItems = [
    { id: 'overview', label: 'الرئيسية', icon: LayoutGrid },
    { id: 'devices', label: 'الأجهزة والجلسات', icon: Gamepad2 },
    { id: 'products', label: 'الطلبات والمنتجات', icon: Zap },
    { id: 'intake', label: 'توريد المخزون', icon: Plus },
    { id: 'payments', label: 'الفواتير والمدفوعات', icon: WalletCards },
    { id: 'debts', label: 'الديون', icon: Receipt },
    { id: 'worker-withdrawals', label: 'مسحوبات العاملين', icon: Banknote },
    { id: 'drinks', label: 'مشروباتي', icon: Zap },
    { id: 'shift', label: 'شيفتي', icon: ClipboardCheck },
    { id: 'history', label: 'سجل نشاطي', icon: History },
  ]

  const status = { available: { label: 'متاح', cls: 'available' }, playing: { label: 'قيد التشغيل', cls: 'playing' }, maintenance: { label: 'صيانة', cls: 'maintenance' } }

  const deviceNameOf = (deviceId: string | null | undefined) => devices.find((d) => d.id === deviceId)?.name ?? 'غير معروف'
  // The device state decides whether the play time is extrapolated between list refreshes: a paused session is not.
  const pausedStateOf = (deviceId: string | null | undefined): boolean | null => {
    const device = devices.find((d) => d.id === deviceId)
    return device ? (device.apiStatus ?? '').toLowerCase() === 'paused' : null
  }
  const timedSessions = activeSessions.map((session) => ({ ...session, paused: pausedStateOf(session.currentDeviceId) }))
  const warnings = dueWarnings(timedSessions, warnNow, dismissals)
  const liveSession = selectedDevice ? activeSessions.find((x) => x.currentDeviceId === selectedDevice.id) : undefined
  // The live id wins; the pinned one keeps the panel of a session that has just ended.
  const panelSession = liveSession?.id ?? panelSessionId
  function answerWarning(sessionId: string, limitKey: string) {
    setDismissals((previous) => {
      const next = dismissWarning(previous, sessionId, limitKey)
      saveDismissals(window.localStorage, next)
      return next
    })
  }

  return (
    <main className="app-shell" dir="rtl">
      <SessionAlarmHost sessions={timedSessions} sessionsKnown={sessionsKnown} />
      <aside className={`sidebar ${mobileNav ? 'mobile-open' : ''}`}>
        <div className="brand-row">
          <div className="brand-mark"><GhostMark size={22} /></div>
          <div><strong>GHOST</strong><span>صالة الألعاب</span></div>
          <button className="icon-button mobile-close" aria-label="إغلاق القائمة" onClick={() => setMobileNav(false)}><X size={18} /></button>
        </div>
        <div className="venue-card"><span className="venue-dot" />نقطة التشغيل</div>
        <nav className="nav-list" aria-label="تنقل الموظف">
          <p className="nav-label">مساحة العمل</p>
          {navItems.map((item) => {
            const Icon = item.icon
            return <button key={item.id} data-testid={`nav-${item.id}`} className={`nav-item ${activeNav === item.id ? 'active' : ''}`} onClick={() => { setActiveNav(item.id); setMobileNav(false) }}><Icon size={19} /><span>{item.label}</span></button>
          })}
        </nav>
        <div className="sidebar-bottom"><div className="user-card"><div className="avatar">{(userName ?? '').trim().charAt(0) || 'م'}</div><div><strong>{userName}</strong><small>حساب الكاشير</small></div><MoreHorizontal size={18} /></div><button className="logout" onClick={onLogout}><LogOut size={17} /> تسجيل الخروج</button></div><p className="sidebar-credit">تطوير يوسف القاضي</p>
      </aside>

      <section className="content-area">
        <header className="topbar"><button className="icon-button menu-button" onClick={() => setMobileNav(true)} aria-label="فتح القائمة"><Menu size={21} /></button><div className="breadcrumbs"><span>مساحة الموظفين</span><ChevronLeft size={14} /><strong>{navItems.find(n => n.id === activeNav)?.label}</strong></div><div className="top-actions"><div className="sync-state"><span /> {devicesLoading ? 'جاري الاتصال' : devicesError ? 'تعذر الاتصال' : 'متصل'}</div><ThemeToggle /></div></header>

        {shiftError && <div className="notice-bar" role="alert"><div className="notice-icon"><ShieldCheck size={17} /></div><div><strong>تعذر التحقق من الشيفت المفتوح</strong><p>قد لا تظهر حالة الشيفت بشكل صحيح. تأكد من الاتصال ثم أعد المحاولة.</p><button type="button" className="link-button" onClick={refresh}>إعادة المحاولة</button></div></div>}

        {/* Pinned until every day-rate worker is answered (owner, 4 Dec 2026). It shows itself only when a shift is open,
            it is the first thing on his home screen, and it is not on the till screen where the pay button wins. */}
        {showsAttendanceCard(activeNav) && <WorkerAttendanceCard token={token} />}

        {activeNav === 'overview' && <>
          <StaffTasks token={token} />
          <div className="page-heading"><div><p className="eyebrow">لوحة التشغيل اليومية</p><h1>{greetingText({ fullName: userName, welcomeName })}</h1><p className="subheading">أنت على الشيفت الآن. هذه نظرة سريعة على ما يحتاج انتباهك.</p></div><div className="shift-pill"><span className="live-pulse" /><div><b>شيفتك الحالية</b><strong>{shift ? 'مفتوحة' : 'غير مفتوحة'}</strong></div><ArrowLeftRight size={17} /></div></div>
          {warnings.map((warning) => { const session = activeSessions.find((item) => item.id === warning.sessionId); return session ? <SessionEndWarning key={warning.sessionId} token={token} sessionId={warning.sessionId} deviceName={deviceNameOf(session.currentDeviceId)} remainingSeconds={warning.remainingSeconds} onDismiss={() => answerWarning(warning.sessionId, warning.limitKey)} onChanged={refresh} /> : null })}
          <div className="section-header"><div><h2>الأجهزة والجلسات</h2><p>إدارة سريعة لحالة الأجهزة في مساحتك</p></div><div className="legend"><span><i className="dot green" /> متاح <b>{devices.filter((d) => d.status === 'available').length}</b></span><span><i className="dot amber" /> قيد التشغيل <b>{devices.filter((d) => d.status === 'playing').length}</b></span><span><i className="dot red" /> صيانة <b>{devices.filter((d) => d.status === 'maintenance').length}</b></span></div></div>
          {devicesLoading && <div className="notice-bar"><div className="notice-icon"><Gamepad2 size={17} /></div><div><strong>جاري تحميل الأجهزة</strong><p>يرجى الانتظار.</p></div></div>}{devicesError && <div className="notice-bar"><div className="notice-icon"><ShieldCheck size={17} /></div><div><strong>تعذر تحميل الأجهزة</strong><p>{devicesError}</p></div></div>}{!devicesLoading && !devicesError && devices.length === 0 && <div className="notice-bar"><div className="notice-icon"><Gamepad2 size={17} /></div><div><strong>لا توجد أجهزة مسجلة</strong><p>أضف الأجهزة من النظام ثم أعد تحميل الصفحة.</p></div></div>}<div className="device-groups">{Object.entries(grouped).map(([room, roomDevices]) => <section className="room-section" key={room}><div className="room-title"><div><h3>{room}</h3><span>{devicesCount(roomDevices.length)} · <b>{roomDevices.filter(d => d.status === 'available').length} متاحة الآن</b></span></div></div><div className="device-grid">{roomDevices.map((device) => <button className={`device-card ${device.status}`} key={device.id} onClick={() => device.status !== 'maintenance' && setSelectedDevice(device)} disabled={device.status === 'maintenance'}><div className="device-card-top"><span className={`status-label ${status[device.status].cls}`}><i />{deviceLabel(device)}</span></div><div className="device-icon"><Gamepad2 size={23} /></div><h4>{device.name}</h4><p>{device.type}</p>{device.status === 'playing' && <div className="session-info"><span><Clock3 size={14} /> قيد التشغيل</span></div>}{device.status === 'playing' && <span className="start-hint">فتح الجلسة الجارية <Zap size={14} /></span>}{device.status === 'available' && <span className="start-hint">عرض إعدادات الجلسة <Zap size={14} /></span>}{device.status === 'maintenance' && <span className="maintenance-note">غير متاح مؤقتاً</span>}</button>)}</div></section>)}</div>
          
        </>}

        {activeNav === 'devices' && <DevicesView token={token} sessionOf={(id) => activeSessions.find((x) => x.currentDeviceId === id)?.id ?? null} devices={devices} onBack={() => setActiveNav('overview')} onSelect={(device) => { setSelectedDevice(device); setPanelSessionId(activeSessions.find((x) => x.currentDeviceId === device.id)?.id ?? null) }} />}
        {activeNav === 'products' && <StaffPos cashierName={userName} initialSessionId={billSession} onSessionConsumed={() => setBillSession(null)} token={token} shiftId={shift?.id ?? null} isAdmin={isAdmin} />}
        {activeNav === 'intake' && <div className="inner-page"><StaffIntake token={token} shiftId={shift?.id ?? null} isAdmin={isAdmin} onOpenShift={() => setActiveNav('shift')} /></div>}
        {activeNav === 'payments' && <div className="inner-page"><InvoicesPanel token={token} isAdmin={isAdmin} /></div>}
        {activeNav === 'debts' && <div className="inner-page"><StaffDebts token={token} shiftId={shift?.id ?? null} onOpenShift={() => setActiveNav('shift')} /></div>}
        {activeNav === 'drinks' && <div className="inner-page"><StaffDrinks token={token} /></div>}
        {activeNav === 'worker-withdrawals' && <div className="inner-page"><StaffWorkerWithdrawals token={token} shiftId={shift?.id ?? null} onOpenShift={() => setActiveNav('shift')} /></div>}
        {activeNav === 'shift' && <StaffShiftView token={token} userId={userId} onChanged={refresh} onBack={() => setActiveNav('overview')} />}
        {activeNav === 'history' && <HistoryView token={token} />}
      </section>

      {selectedDevice && !panelSession && selectedDevice.status === 'available' && <StaffDialog label={`جلسة ${selectedDevice.name}`} onClose={closeDevicePanel}><div className="modal-header"><div><span className="eyebrow session-step">إعداد الجلسة</span><h2>بدء جلسة جديدة</h2><p><strong>{selectedDevice.name}</strong> · {selectedDevice.room}</p></div><button className="icon-button" onClick={() => setSelectedDevice(null)} aria-label="إغلاق"><X size={18} /></button></div><div className="mode-select"><label>نوع الجلسة</label><div className="mode-buttons"><button className={mode === 'single' ? 'selected' : ''} onClick={() => setMode('single')}><Gamepad2 size={18} /><strong>فردية</strong></button><button className={mode === 'multi' ? 'selected' : ''} onClick={() => setMode('multi')}><Users size={18} /><strong>متعددة</strong></button>{selectedDevice.rates?.some((item) => item.playType.toLowerCase() === 'movie') && <button className={mode === 'movie' ? 'selected' : ''} data-testid="mode-movie" onClick={() => setMode('movie')}><strong>فيلم</strong></button>}</div></div><div className="form-grid"><div><label>التسعيرة المعتمدة</label><strong>{(() => { const rate = selectedDevice.rates?.find((item) => item.playType.toLowerCase() === mode); return rate ? `${formatMoney(rate.hourlyRate)} / ساعة` : 'لا توجد تسعيرة لهذا النوع. يضبطها المدير من صفحة الأجهزة.' })()}</strong></div><div><label>الشيفت</label><strong>{shift ? 'الشيفت المفتوح جاهز' : <button type="button" className="link-button" onClick={() => { setSelectedDevice(null); setActiveNav('shift') }}>افتح شيفتك أولًا ←</button>}</strong></div></div><div className="special-start"><label className="special-price-toggle"><input type="checkbox" checked={specialOn} onChange={(e) => setSpecialOn(e.target.checked)} /> سعر خاص للمقربين لهذه الجلسة</label>{specialOn && <><CustomerPicker token={token} value={specialCustomer} onChange={setSpecialCustomer} label="اسم المستفيد" required /><p className="modal-note">يُحدَّد من بداية الجلسة فقط ولا يمكن تفعيله بعد البدء.</p></>}</div><div className="alarm-plan"><label htmlFor="alarm-min">مدة الجلسة بالدقائق (اختياري)</label><div className="alarm-plan-row">{[30, 60, 120].map((m) => <button type="button" key={m} className={alarmMin === String(m) ? 'selected' : ''} aria-pressed={alarmMin === String(m)} onClick={() => setAlarmMin(alarmMin === String(m) ? '' : String(m))}>{m === 60 ? 'ساعة' : m === 120 ? 'ساعتان' : '30 د'}</button>)}<input id="alarm-min" inputMode="numeric" placeholder="دقائق" value={alarmMin} onChange={(e) => setAlarmMin(e.target.value)} aria-invalid={alarmMin.trim() !== '' && parseAlarmMinutes(alarmMin) === null} /></div><p className="modal-note">من 5 لـ 720 دقيقة: بيظهر عداد تنازلي للموظف مع تحذير قبل النهاية، والوقت الزيادة بيتحسب بالسعر العادي.</p>{alarmMin.trim() !== '' && parseAlarmMinutes(alarmMin) === null && <p className="admin-login-error" role="alert">اكتب عدد دقائق صحيح من 5 إلى 720 أو اتركه فارغًا.</p>}</div>{startError && <p className="admin-login-error" role="alert">{startError}</p>}{!shift ? <p className="modal-note" data-testid="start-blocked">لا يمكن بدء الجلسة قبل فتح شيفتك. اضغط «افتح شيفتك أولًا» أعلاه.</p> : !selectedDevice?.rates?.some((item) => item.playType.toLowerCase() === mode) ? <p className="modal-note" data-testid="start-blocked">هذا الجهاز بدون سعر لهذا النوع. اطلب من المدير ضبط السعر من صفحة الأجهزة، أو اختر النوع الآخر.</p> : null}<button className="primary-button" disabled={!shift || startBusy || (alarmMin.trim() !== '' && parseAlarmMinutes(alarmMin) === null) || (specialOn && !specialCustomer) || !selectedDevice?.rates?.some((item) => item.playType.toLowerCase() === mode)} onClick={startNow}>{startBusy ? 'جارٍ البدء…' : 'بدء الجلسة'} <ChevronLeft size={16} /></button></StaffDialog>}
      {selectedDevice && liveSession?.needsReview && <StaffDialog label={`جلسة ${selectedDevice.name}`} onClose={closeDevicePanel}><div className="modal-header"><div><h2>{selectedDevice.name}</h2><p>هذه الجلسة بانتظار اعتماد المدير بعد انقطاع الكهرباء. لن تُحسب مدة الانقطاع على العميل، ولا يمكن إنهاؤها أو إصدار فاتورة لها قبل اعتماد المدير.</p></div></div><button className="primary-button" onClick={() => setSelectedDevice(null)}>حسنًا</button></StaffDialog>}
      {selectedDevice && panelSession && !liveSession?.needsReview && <SessionControls token={token} device={{ id: selectedDevice.id, name: selectedDevice.name, apiStatus: selectedDevice.apiStatus ?? '' }} sessionId={panelSession} shiftId={shift?.id ?? null} types={(['Single', 'Multi', 'Movie'] as const).filter((t) => selectedDevice.rates?.some((item) => item.playType.toLowerCase() === t.toLowerCase()))} targets={devices.filter((d) => d.status === 'available').map((d) => ({ id: d.id, name: d.name }))} onClose={closeDevicePanel} onDone={() => { closeDevicePanel(); refresh() }} onOpenProducts={(id) => { setBillSession(`run:${id}`); closeDevicePanel(); setActiveNav('products') }} onBill={(id) => { setBillSession(id); closeDevicePanel(); setActiveNav('products'); refresh() }} />}
    </main>
  )
}

function DevicesView({ devices, onBack, onSelect, token, sessionOf }: { devices: Device[]; onBack: () => void; onSelect: (device: Device) => void; token: string; sessionOf: (deviceId: string) => string | null }) {
  return <div className="inner-page"><button className="back-link" onClick={onBack}><ChevronLeft size={16} /> العودة للرئيسية</button><div className="page-heading compact"><div><p className="eyebrow">التشغيل اليومي · الأجهزة المصرّح بها</p><h1>الأجهزة والجلسات</h1><p className="subheading">اختر جهازاً متاحاً لبدء جلسة وفق التسعيرة المعتمدة.</p></div></div><div className="device-groups">{devices.length === 0 && <div className="notice-bar" style={{margin:0}}><div className="notice-icon"><Gamepad2 size={17} /></div><div><strong>لا توجد أجهزة مسجلة</strong><p>يضيف المدير الأجهزة من لوحة الإدارة، ثم تظهر هنا.</p></div></div>}{Object.entries(devices.reduce<Record<string, Device[]>>((a, d) => { a[d.room] = [...(a[d.room] || []), d]; return a }, {})).map(([room, items]) => <section className="room-section" key={room}><div className="room-title"><div><h3>{room}</h3><span>{items.length} أجهزة · <b>{items.filter((d) => d.status === 'available').length} متاحة</b></span></div></div><div className="device-grid">{items.map((device) => <button className={`device-card ${device.status}`} key={device.id} disabled={device.status === 'maintenance'} onClick={() => onSelect(device)}><div className="device-card-top"><span className={`status-label ${device.status}`}><i />{deviceLabel(device)}</span></div><div className="device-icon"><Gamepad2 size={23} /></div><h4>{device.name}</h4><p>{device.type}</p>{device.status === 'available' ? <span className="start-hint">بدء جلسة فردية أو متعددة <Zap size={14} /></span> : <span className="maintenance-note">{device.status === 'playing' ? <><LiveTimer token={token} sessionId={sessionOf(device.id)} paused={(device.apiStatus ?? '').toLowerCase() === 'paused'} /><br />إدارة الجلسة الجارية</> : 'غير متاح مؤقتاً'}</span>}</button>)}</div></section>)}</div></div>
}


type HistoryRow = { at: string; kind: 'sale' | 'session'; title: string; detail: string; badge: string; tone: 'success' | 'warning' | 'danger'; amount?: number }
const dayLabel = (iso: string) => {
  const d = new Date(iso); const t = new Date(); const y = new Date(); y.setDate(t.getDate() - 1)
  const same = (a: Date, b: Date) => a.toDateString() === b.toDateString()
  return same(d, t) ? 'اليوم' : same(d, y) ? 'أمس' : formatDay(d.toISOString(), VENUE_TZ)
}
function HistoryView({ token }: { token: string }) {
  const [selected, setSelected] = useState<HistoryRow | null>(null)
  const [rows, setRows] = useState<HistoryRow[] | null>(null)
  const [error, setError] = useState('')
  useEffect(() => {
    let cancelled = false
    Promise.all([listSales(token), listSessions(token, { pageSize: 50 }), getDevices(token).catch(() => [] as ApiDevice[])])
      .then(([sales, sessions, devices]) => {
        if (cancelled) return
        const deviceName = new Map(devices.map((d) => [d.id, d.name]))
        const num = new Intl.NumberFormat('ar-EG-u-nu-latn')
        const items: HistoryRow[] = [
          ...sales.map((x): HistoryRow => ({ at: x.createdAt, kind: 'sale', title: `فاتورة ${x.invoiceNumber}`, detail: x.items.map((i) => `${itemDescriptionLabel(i.description)} × ${num.format(i.quantity)}`).join('، ') || 'بيع', badge: ({ Paid: 'مدفوعة', Refunded: 'مستردة', Voided: 'ملغاة', Draft: 'مسودة' } as Record<string, string>)[x.status] ?? 'حالة غير معروفة', tone: x.status === 'Paid' ? 'success' : ['Refunded', 'Voided'].includes(x.status) ? 'danger' : 'warning', amount: x.total })),
          ...sessions.items.map((x): HistoryRow => ({ at: x.startedAt, kind: 'session', title: `جلسة لعب${x.currentDeviceId && deviceName.get(x.currentDeviceId) ? ` · ${deviceName.get(x.currentDeviceId)}` : ''}`, detail: x.status === 'Active' ? 'قيد التشغيل الآن' : x.status === 'Completed' ? 'انتهت وبانتظار الفاتورة أو تمت فوترتها' : 'ملغاة', badge: x.status === 'Active' ? 'نشطة' : x.status === 'Completed' ? 'مكتملة' : 'ملغاة', tone: x.status === 'Active' || x.status === 'Completed' ? 'success' : 'danger' })),
        ].sort((p, q) => q.at.localeCompare(p.at)).slice(0, HISTORY_LIMIT)
        setRows(items)
      })
      .catch((e: unknown) => { if (!cancelled) setError(e instanceof Error ? e.message : 'تعذر تحميل السجل.') })
    return () => { cancelled = true }
  }, [token])
  const groups: { label: string; rows: HistoryRow[] }[] = []
  for (const r of rows ?? []) { const l = dayLabel(r.at); const g = groups[groups.length - 1]; if (g && g.label === l) g.rows.push(r); else groups.push({ label: l, rows: [r] }) }
  return <div className="inner-page">
    <div className="page-heading compact"><div><p className="eyebrow">سجل النشاط</p><h1>سجل نشاطي</h1><p className="subheading">آخر {HISTORY_LIMIT} عملية من فواتيرك وجلساتك، مرتبة من الأحدث.</p></div></div>
    {error && <p role="alert">{error}</p>}
    {rows === null && !error && <p>جارٍ التحميل…</p>}
    {rows && rows.length === 0 && <Empty title="لا توجد عمليات بعد" description="تظهر هنا أحدث الفواتير والجلسات بعد تسجيلها." />}
    {groups.map((g) => <section key={g.label} className="tl-group" aria-label={g.label}>
      <h3 className="tl-day">{g.label}</h3>
      <ol className="calm-history-list">{g.rows.map((r, i) => <li key={i} className="calm-device-row">
        <strong>{r.title}</strong><Badge tone={r.tone}>{r.badge}</Badge>
        <time className="calm-device-rate" dateTime={r.at}>{formatClock(r.at, VENUE_TZ)}</time>
        <Button variant="secondary" size="sm" onClick={() => setSelected(r)}>تفاصيل</Button>
      </li>)}</ol>
    </section>)}
    {selected && <Drawer title={selected.title} onClose={() => setSelected(null)}>
      <dl className="calm-detail-list"><div><dt>الحالة</dt><dd>{selected.badge}</dd></div><div><dt>الوقت</dt><dd>{formatDayTime(selected.at, VENUE_TZ)}</dd></div></dl>
      <DrawerMore><p>{selected.detail}</p></DrawerMore>
    </Drawer>}
  </div>
}
