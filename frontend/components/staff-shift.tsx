'use client'

import { useEffect, useState, type FormEvent } from 'react'
import { parseMoney } from '@/lib/money'
import { ChevronLeft, TriangleAlert, ClipboardCheck } from 'lucide-react'
import { StaffDrawerWithdrawals } from '@/components/staff-drawer-withdrawals'
import { closeShift, ensureBusinessDay, getCurrentBusinessDay, getCurrentShift, getExpectedOpening, openShift, type ApiBusinessDay, type ApiShift } from '@/lib/ghost-api'
import { formatMoney as money } from '@/lib/money'
import { formatDayTime, VENUE_TZ } from '@/lib/dates'

const time = (iso: string) => formatDayTime(iso, VENUE_TZ)

/** Live shift screen: open with opening cash, see the open shift, close with the counted cash. The server decides expected cash and differences. */
export function StaffShiftView({ token, userId, onBack, onChanged }: { token: string; userId: string; onBack: () => void; onChanged?: () => void }) {
  const [loading, setLoading] = useState(true)
  const [day, setDay] = useState<ApiBusinessDay | null>(null)
  const [shift, setShift] = useState<ApiShift | null>(null)
  const [cash, setCash] = useState('')
  const [reason, setReason] = useState('')
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')
  const [closed, setClosed] = useState(false)
  const [closedShort, setClosedShort] = useState(false)
  const [closedDebt, setClosedDebt] = useState(false)
  const [deficitOnMe, setDeficitOnMe] = useState(false)
  // What the drawer holds now (the last closed shift's counted cash). The next shift opens with exactly this.
  const [drawerHolds, setDrawerHolds] = useState<number | null>(null)

  const [reloadKey, setReloadKey] = useState(0)
  useEffect(() => {
    let cancelled = false
    Promise.all([getCurrentShift(token), getCurrentBusinessDay(token)])
      .then(async ([currentShift, currentDay]) => {
        if (!cancelled) { setShift(currentShift); setDay(currentDay) }
      })
      .catch((reason: unknown) => { if (!cancelled) setError(reason instanceof Error ? reason.message : 'تعذر تحميل بيانات الشيفت.') })
      .finally(() => { if (!cancelled) setLoading(false) })
    return () => { cancelled = true }
  }, [token, reloadKey])

  useEffect(() => {
    if (shift) return
    let cancelled = false
    getExpectedOpening(token).then((r) => {
      if (cancelled) return
      setDrawerHolds(r.amount)
      // The drawer holds exactly what the last shift closed with, so that is the amount to open with: prefill it and let
      // the cashier confirm. They can still type another number, and the rule below stops them if it does not match.
      // A clean database has no previous closing, so the drawer holds zero and the field starts at 0 rather than empty:
      // the cashier confirms a number instead of facing a required field the server would refuse.
      // Nothing is typed at opening: the recorded balance IS the opening amount (the owner, 19:13).
      setCash('')
    }).catch(() => undefined)
    return () => { cancelled = true }
  }, [token, shift, reloadKey])

  const amount = parseMoney(cash)
  const validAmount = cash.trim() !== '' && Number.isFinite(amount) && amount >= 0
  // The number the server will record: counted cash minus expected. Computed here only for display, never sent.
  const difference = validAmount && shift ? amount - shift.expectedCash : null

  async function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    if (busy) return
    // Opening has nothing to type: the drawer's recorded balance is the opening amount. Closing still needs the count.
    if (!shift && drawerHolds === null) return
    if (shift && !validAmount) return
    setBusy(true)
    setError('')
    try {
      if (!shift) {
        const dayId = day?.id ?? (await ensureBusinessDay(token)).businessDayId // the venue opens every day: the first shift opens the day
        await openShift(token, dayId, userId, drawerHolds ?? 0)
        setCash('')
      } else {
        const result = await closeShift(token, shift.businessDayId, shift.id, amount, reason.trim() || undefined, deficitOnMe) as { belowRequired?: boolean; staffDebtRecorded?: boolean } | null
        setClosedShort(result?.belowRequired === true)
        setClosedDebt(result?.staffDebtRecorded === true)
        setClosed(true)
        setCash('')
        setReason('')
        setDeficitOnMe(false)
      }
      onChanged?.()
      setReloadKey((k) => k + 1)
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : 'تعذر إكمال العملية.')
    } finally {
      setBusy(false)
    }
  }
  return <div className="inner-page">
    <button className="back-link" onClick={onBack}><ChevronLeft size={16} /> العودة للتشغيل</button>
    <div className="page-heading compact"><div><p className="eyebrow">الشيفتات والخزينة</p><h1>الشيفت الحالي</h1><p className="subheading">افتح الشيفت برصيد الخزينة، وأغلقه بعد عدّ النقدية. النظام يحسب المتوقع والفرق.</p></div></div>
    {loading && <div className="notice-bar" aria-live="polite"><div className="notice-icon"><ClipboardCheck size={17} /></div><div><strong>جاري التحميل</strong><p>يرجى الانتظار.</p></div></div>}
    {error && <div className="notice-bar" role="alert"><div className="notice-icon"><TriangleAlert size={17} /></div><div><strong>تعذر الإكمال</strong><p>{error}</p></div></div>}
    {closed && !shift && <div className="notice-bar" aria-live="polite"><div className="notice-icon"><ClipboardCheck size={17} /></div><div><strong>تم إغلاق الشيفت</strong><p>{closedDebt ? 'تم تسجيل النقدية المعدودة، والعجز اتسجل كدين عليك عند الأدمن.' : closedShort ? 'تم تسجيل النقدية المعدودة وسبب الفرق. النقدية أقل من المطلوب وتم إبلاغ الأدمن.' : 'تم تسجيل النقدية المعدودة.'}</p></div></div>}
    {!loading && shift && <section className="panel" aria-label="الشيفت المفتوح">
      <div className="panel-heading"><div><h2>شيفت مفتوح</h2><p>الدرج بيتحسب عند الإغلاق: عدّ النقدية وأدخل المبلغ تحت.</p></div></div>
      <dl className="shift-figures" data-testid="shift-figures">
        <div><dt>بدأ الشيفت</dt><dd>{time(shift.openedAt)}</dd></div>
        <div><dt>النقدية الافتتاحية</dt><dd>{money(shift.openingCash)}</dd></div>
        <div><dt>المتوقع في الدرج</dt><dd>{money(shift.expectedCash)}</dd></div>
      </dl>
    </section>}
    {!loading && shift && <StaffDrawerWithdrawals token={token} shiftId={shift.id} />}
    {!loading && <form className="panel shift-close-card app-form" onSubmit={submit}>
      <div className="panel-heading app-form-wide"><div><h2>{shift ? 'إغلاق الشيفت' : 'فتح شيفت'}</h2><p>{shift ? 'أدخل النقدية الفعلية في الدرج.' : 'الشيفت بيفتح برصيد الدرج المسجل، مفيش أرقام تتكتب هنا.'}</p></div></div>
      {!shift && <p className="subheading" data-testid="opening-drawer">{drawerHolds === null ? 'جاري تحميل رصيد الدرج…' : `الدرج فيه ${money(drawerHolds)} ج.م من آخر إغلاق، والشيفت هيفتح بيهم.`}</p>}
      {shift && <label>النقدية المعدودة (ج.م)<input inputMode="decimal" required value={cash} onChange={(e) => setCash(e.target.value)} dir="ltr" /></label>}
      {shift && <div className="close-figure"><span>المتوقع في الدرج</span><strong>{money(shift.expectedCash)}</strong></div>}
      {shift && <div className="close-figure"><span>الفرق (المعدود − المتوقع)</span><strong data-testid="close-difference" className={difference === null ? 'is-idle' : difference < 0 ? 'is-short' : difference > 0 ? 'is-over' : 'is-even'}>{difference === null ? '—' : difference === 0 ? 'مطابق' : difference < 0 ? `عجز ${money(-difference)}` : `زيادة ${money(difference)}`}</strong></div>}
      {cash.trim() !== '' && !validAmount && <p className="app-form-wide" role="alert" style={{ color: 'var(--danger, #c0392b)', fontSize: 12, margin: '4px 0 0' }}>اكتب المبلغ بالأرقام.</p>}
      {shift && <div className="shift-deficit" data-testid="deficit-row">
        <input type="checkbox" id="deficit-on-me" checked={deficitOnMe} onChange={(e) => setDeficitOnMe(e.target.checked)} data-testid="deficit-on-me" />
        <label htmlFor="deficit-on-me">العجز عليّ: سجّله دين باسمي يتسدد بعدين بدل ما يتحمله المكان.</label>
      </div>}
      {shift && <label className="app-form-wide">سبب الفرق (اختياري)<input maxLength={500} value={reason} onChange={(e) => setReason(e.target.value)} /><small className="app-form-hint">لو النقدية أقل من المتوقع، اكتب السبب هنا.</small></label>}
      <div className="app-form-actions app-form-wide">
        <button type="submit" disabled={busy || (shift ? !validAmount : drawerHolds === null)}>{busy ? 'جارٍ الحفظ…' : shift ? 'إغلاق الشيفت' : 'فتح الشيفت'}</button>
        {!busy && shift && !validAmount && <p className="app-form-note" data-testid="close-disabled-reason">اكتب النقدية المعدودة الأول عشان تقدر تغلق.</p>}
        {!busy && !shift && drawerHolds === null && <p className="app-form-note" data-testid="open-disabled-reason">مستني رصيد الدرج يتحمّل.</p>}
      </div>
    </form>}
  </div>
}
