'use client'

import { StaffDialog } from '@/components/staff-dialog'
import { SessionEndWarning } from '@/components/session-end-warning'
import { MAX_EXTRA_MINUTES, MIN_EXTRA_MINUTES, validExtraMinutes } from '@/lib/session-extension'
import { useEffect, useState } from 'react'
import { Gamepad2, Pause, Play, X } from 'lucide-react'
import { useConfirm } from '@/components/confirm-dialog'
import { SessionItemsPanel } from '@/components/session-items-panel'
import { LiveTimer, computeUsage, formatElapsed, formatMoney, useSessionDetail } from '@/components/session-live'
import { cancelSecondsLeft as secondsLeftInWindow } from '@/lib/duration'
import { cancelSession, changePlayType, completeSession, pauseSession, resumeSession, transferSession, updateTimeLimit, type PlayTypeName, type SessionCancelReason } from '@/lib/ghost-api'
import { ErrorDetails } from '@/components/error-details'
import { rawErrorDetails } from '@/lib/error-details'

export type ControlDevice = { id: string; name: string; apiStatus: string }
export type TransferTarget = { id: string; name: string }

/** Actions on a running session. The server enforces every rule (state, shift, rates); the UI shows its Arabic error. */
export function SessionControls({ token, device, sessionId, shiftId, targets, types, onClose, onDone, onBill, onOpenProducts }: {
  types?: PlayTypeName[];
  onBill?: (sessionId: string) => void;
  onOpenProducts?: (sessionId: string) => void;
  token: string; device: ControlDevice; sessionId: string | null; shiftId: string | null
  targets: TransferTarget[]; onClose: () => void; onDone: () => void
}) {
  const confirm = useConfirm()
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')
  const [errorDetails, setErrorDetails] = useState<string | undefined>()
  const [target, setTarget] = useState('')
  const [playTypeChoice, setPlayTypeChoice] = useState<PlayTypeName | null>(null)
  const [endedAt, setEndedAt] = useState<number | null>(null)
  const [tlRefresh, setTlRefresh] = useState(0)
  const [extraMinutes, setExtraMinutes] = useState('30')
  const [cancelReason, setCancelReason] = useState<SessionCancelReason>('ChangedMind')
  const [cancelDetails, setCancelDetails] = useState('')
  const [nowTick, setNowTick] = useState(() => Date.now())
  const [warningAnswered, setWarningAnswered] = useState(false)
  useEffect(() => {
    const t = setInterval(() => setNowTick(Date.now()), 1000)
    return () => clearInterval(t)
  }, [])
  const ended = endedAt !== null
  const detail = useSessionDetail(token, ended ? sessionId : null)
  const liveDetail = useSessionDetail(token, sessionId, tlRefresh)
  const limitSeconds = liveDetail?.timeLimitMinutes ? liveDetail.timeLimitMinutes * 60 : null
  const atLimit = !ended && limitSeconds !== null && (limitSeconds - computeUsage(liveDetail!, nowTick).seconds) <= 0
  // The five-minute warning follows the wall-clock end (start + chosen minutes), which is the moment the server closes
  // the session; the countdown above it keeps showing played time, which excludes pauses.
  const limitEndsIn = !ended && liveDetail?.timeLimitMinutes
    ? Math.ceil((new Date(liveDetail.startedAt).getTime() + liveDetail.timeLimitMinutes * 60_000 - nowTick) / 1000)
    : null
  // The transfer starts from the session's current play type, so a transfer does not silently change it.
  const currentType = liveDetail?.segments[liveDetail.segments.length - 1]?.playType as PlayTypeName | undefined
  const playType: PlayTypeName = playTypeChoice ?? currentType ?? 'Single'
  const setPlayType = setPlayTypeChoice
  const paused = device.apiStatus.toLowerCase() === 'paused'
  // Owner's ruling 3 Dec 22:35: any session can be cancelled free in its first minutes; after that it bills normally.
  // The server owns the number and the decision; this only decides what the screen offers.
  const cancelWindowSeconds = liveDetail?.cancelWindowSeconds ?? 300
  const cancelSecondsLeft = liveDetail ? secondsLeftInWindow(liveDetail.startedAt, cancelWindowSeconds, nowTick) : 0
  const canCancelFree = !ended && !!liveDetail && cancelSecondsLeft >= 0 && Date.now() - new Date(liveDetail.startedAt).getTime() <= cancelWindowSeconds * 1000

  async function run(action: () => Promise<unknown>, stay = false) {
    if (busy) return
    setBusy(true)
    setError(''); setErrorDetails(undefined)
    try { await action(); if (!stay) onDone() } catch (reason) { setError(reason instanceof Error ? reason.message : 'تعذر إكمال العملية.'); setErrorDetails(rawErrorDetails(reason)) } finally { setBusy(false) }
  }

  async function endSession() {
    if (!(await confirm({ title: 'إنهاء الجلسة', danger: true, confirmLabel: 'نعم، أنهِ الجلسة', message: `إنهاء جلسة ${device.name} الآن؟ سيتوقف الوقت ويُحسب المبلغ.` }))) return
    void run(async () => { await completeSession(token, sessionId!, shiftId!); setEndedAt(Date.now()) }, true)
  }

  async function cancelSessionFree() {
    if (!(await confirm({ title: 'إلغاء الجلسة مجانًا', danger: true, confirmLabel: 'نعم، ألغِ الجلسة', message: `إلغاء جلسة ${device.name} بدون أي حساب؟ لن يُخصم منك شيء ولن يُسجَّل عجز.` }))) return
    void run(async () => { await cancelSession(token, sessionId!, shiftId!, cancelReason, cancelReason === 'Other' ? cancelDetails : undefined); setEndedAt(Date.now()) }, true)
  }

  return <StaffDialog label={`إدارة جلسة ${device.name}`} onClose={onClose}>
    <div className="modal-header"><div><span className="eyebrow session-step">إدارة الجلسة</span><h2>{device.name}</h2><p>{paused ? 'الجلسة متوقفة مؤقتًا' : 'الجلسة قيد التشغيل'}</p></div><button className="icon-button" onClick={onClose} aria-label="إغلاق"><X size={18} /></button></div>
    {!sessionId && <p role="alert">لم يتم العثور على جلسة نشطة لهذا الجهاز. حدّث الصفحة.</p>}
    {sessionId && ended && <div className="bill-panel">
      <h3>انتهت الجلسة</h3>
      {detail ? (() => { const u = computeUsage(detail, endedAt ?? 0); const seg = detail.segments[detail.segments.length - 1]; return <dl className="bill-rows"><div><dt>مدة اللعب</dt><dd>{formatElapsed(u.seconds)}</dd></div>{seg && <div><dt>سعر الساعة</dt><dd>{formatMoney(seg.appliedHourlyRate)}</dd></div>}<div><dt>قيمة الوقت (تقديرية)</dt><dd>{formatMoney(u.cost)}</dd></div></dl> })() : <p>جاري تحميل التفاصيل…</p>}
      <p className="ov-empty">الفاتورة النهائية تُحسب عند المحاسبة، ويمكنك إضافة مشروبات أو منتجات عليها.</p>
      <button className="primary-button" onClick={() => { onBill?.(sessionId); onDone() }}>المحاسبة وإضافة منتجات</button>
      <button className="link-button" onClick={onDone}>لاحقًا</button>
    </div>}
    {sessionId && !ended && <>
      <div className="bill-live"><span>الوقت المنقضي</span><LiveTimer token={token} sessionId={sessionId} paused={paused} refreshKey={tlRefresh} /></div>
      {!ended && limitEndsIn !== null && limitEndsIn > 0 && limitEndsIn <= 300 && !warningAnswered &&
        <SessionEndWarning token={token} sessionId={sessionId} deviceName={device.name} remainingSeconds={limitEndsIn} onDismiss={() => setWarningAnswered(true)} onChanged={() => setTlRefresh((k) => k + 1)} />}
      {atLimit && <div className="notice-bar" style={{ margin: 0 }} role="alert">
        <div><strong>خلص وقت الجلسة</strong>
          <p>الوقت الزيادة بيتحسب بالسعر العادي. اختار:</p>
          <div className="mode-buttons">
            <button disabled={busy || !shiftId} onClick={() => void endSession()}><strong>إنهاء الجلسة</strong></button>
            <button disabled={busy} data-testid="make-open-ended" onClick={() => run(async () => { await updateTimeLimit(token, sessionId, { makeOpenEnded: true }); setTlRefresh((k) => k + 1) }, true)}><strong>خلّيها مفتوحة</strong></button>
          </div>
          <div className="form-grid">
            <label>زود وقت (دقائق)
              <input type="number" min={MIN_EXTRA_MINUTES} max={MAX_EXTRA_MINUTES} value={extraMinutes} onChange={(e) => setExtraMinutes(e.target.value)} aria-describedby="extra-minutes-rule" /></label>
            <small id="extra-minutes-rule">من {MIN_EXTRA_MINUTES} إلى {MAX_EXTRA_MINUTES} دقيقة، رقم صحيح.</small>
          </div>
          <button className="primary-button" disabled={busy || validExtraMinutes(extraMinutes) === null} data-testid="extend-time" onClick={() => run(async () => { await updateTimeLimit(token, sessionId, { extraMinutes: validExtraMinutes(extraMinutes)! }); setTlRefresh((k) => k + 1) }, true)}>زود الوقت</button>
        </div>
      </div>}
      <SessionItemsPanel token={token} sessionId={sessionId} deviceName={device.name} />
      {onOpenProducts && <button type="button" className="link-button" data-testid="open-full-products" onClick={() => { onOpenProducts(sessionId); onDone() }}>فتح صفحة المنتجات الكاملة لهذه الجلسة ←</button>}
      <div className="mode-buttons">
        {paused
          ? <button disabled={busy} onClick={() => run(() => resumeSession(token, sessionId))}><Play size={18} /><strong>استئناف</strong></button>
          : <button disabled={busy} onClick={() => run(() => pauseSession(token, sessionId))}><Pause size={18} /><strong>إيقاف مؤقت</strong></button>}
        <button disabled={busy || !shiftId} title={shiftId ? undefined : 'افتح شيفتك أولًا'} onClick={() => void endSession()}><Gamepad2 size={18} /><strong>إنهاء الجلسة</strong></button>
      </div>
      {currentType && (types ?? []).filter((t) => t !== currentType).length > 0 && <div className="mode-buttons">
        {(types ?? []).filter((t) => t !== currentType).map((t) => <button key={t} disabled={busy || paused} data-testid={`switch-${t.toLowerCase()}`} onClick={() => run(() => changePlayType(token, sessionId, t))}><strong>{t === 'Movie' ? 'تحويل إلى فيلم' : t === 'Multi' ? 'تحويل إلى متعددة' : 'تحويل إلى فردية'}</strong></button>)}
      </div>}
      {canCancelFree
        ? <div className="cancel-session-box" data-testid="cancel-session-box">
            <p><strong>إلغاء الجلسة مجانًا</strong> متاح {formatElapsed(cancelSecondsLeft)} أخرى. بعد كده الجلسة بتتحسب عادي.</p>
            <div className="form-grid">
              <div><label htmlFor="cancel-reason">سبب الإلغاء</label>
                <select id="cancel-reason" data-testid="cancel-reason" value={cancelReason} onChange={(e) => setCancelReason(e.target.value as SessionCancelReason)}>
                  <option value="ChangedMind">العميل غيّر رأيه</option>
                  <option value="WrongDevice">جهاز غلط</option>
                  <option value="MovedSeat">غيّر المكان</option>
                  <option value="OperatorError">خطأ من الموظف</option>
                  <option value="Other">سبب آخر</option>
                </select></div>
              {cancelReason === 'Other' && <div><label htmlFor="cancel-details">اكتب السبب</label>
                <input id="cancel-details" data-testid="cancel-details" value={cancelDetails} maxLength={200} onChange={(e) => setCancelDetails(e.target.value)} /></div>}
            </div>
            <button type="button" className="secondary-button" data-testid="cancel-session-free" disabled={busy || !shiftId || (cancelReason === 'Other' && !cancelDetails.trim())} onClick={() => void cancelSessionFree()}>إلغاء الجلسة بدون حساب</button>
          </div>
        : <p className="ov-empty" data-testid="cancel-window-over">مهلة الإلغاء المجاني انتهت. أنهِ الجلسة وستُحسب المدة عادي.</p>}
      <div className="form-grid">
        <div><label>نقل إلى جهاز متاح</label>
          <select value={target} onChange={(e) => setTarget(e.target.value)}><option value="">اختر جهازًا</option>{targets.map((t) => <option key={t.id} value={t.id}>{t.name}</option>)}</select></div>
        <div><label>نوع الجلسة بعد النقل</label>
          <select value={playType} onChange={(e) => setPlayType(e.target.value as PlayTypeName)}><option value="Single">فردية</option><option value="Multi">متعددة</option><option value="Movie">فيلم</option></select></div>
      </div>
      <button className="primary-button" disabled={busy || !target} onClick={() => run(() => transferSession(token, sessionId, target, playType))}>نقل الجلسة</button>
    </>}
    {error && <p className="admin-login-error" role="alert">{error}<ErrorDetails text={errorDetails} /></p>}
  </StaffDialog>
}
