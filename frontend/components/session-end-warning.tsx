'use client'

import { useState } from 'react'
import { updateTimeLimit } from '@/lib/ghost-api'
import { formatWarningClock } from '@/lib/session-warning'

/**
 * The five-minute warning before a timed session ends (owner, 5 Dec 2026).
 * «هيخلص ويقوم» changes nothing: the session closes at its end time as planned. «هيكمل» extends it through the one
 * extension path the app already has (extra minutes or open-ended); the server bills the added time at the normal rate.
 */
export function SessionEndWarning({ token, sessionId, deviceName, remainingSeconds, onDismiss, onChanged }: {
  token: string
  sessionId: string
  deviceName: string
  remainingSeconds: number
  onDismiss: () => void
  onChanged: () => void
}) {
  const [busy, setBusy] = useState(false)
  const [choosing, setChoosing] = useState(false)
  const [error, setError] = useState('')

  async function extend(minutes: number | null) {
    if (busy) return
    setBusy(true)
    setError('')
    try {
      await updateTimeLimit(token, sessionId, minutes === null ? { makeOpenEnded: true } : { extraMinutes: minutes })
      onChanged()
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : 'تعذر تمديد الوقت. حاول تاني.')
    } finally {
      setBusy(false)
    }
  }

  return (
    <div className="notice-bar session-end-warning" role="status" data-testid={`session-warning-${sessionId}`}>
      <div>
        <strong>جهاز {deviceName}: باقي {formatWarningClock(remainingSeconds)} على نهاية الوقت</strong>
        <p>لو محدش اختار حاجة، الجلسة هتقفل لوحدها على الميعاد بالظبط. اللاعب هيكمل؟</p>
        {!choosing
          ? <div className="mode-buttons">
              <button type="button" data-testid={`warning-finish-${sessionId}`} disabled={busy} onClick={onDismiss}><strong>هيخلص ويقوم</strong></button>
              <button type="button" data-testid={`warning-continue-${sessionId}`} disabled={busy} onClick={() => setChoosing(true)}><strong>هيكمل</strong></button>
            </div>
          : <div className="mode-buttons">
              <button type="button" data-testid={`warning-plus-30-${sessionId}`} disabled={busy} onClick={() => void extend(30)}><strong>+٣٠ دقيقة</strong></button>
              <button type="button" data-testid={`warning-plus-60-${sessionId}`} disabled={busy} onClick={() => void extend(60)}><strong>+ساعة</strong></button>
              <button type="button" data-testid={`warning-open-${sessionId}`} disabled={busy} onClick={() => void extend(null)}><strong>وقت مفتوح</strong></button>
            </div>}
        {error && <p className="admin-login-error" role="alert">{error}</p>}
      </div>
    </div>
  )
}
