'use client'

import { backupNoteLabel, backupStatusLabel, backupTypeLabel } from '@/lib/labels'
import { useToast } from '@/components/toast'
import { ErrorDetails } from '@/components/error-details'
import { rawErrorDetails } from '@/lib/error-details'
import { useState } from 'react'
import { PageHeader } from '@/components/ui/page-header'
import { Status, useLoad, when } from '@/components/admin-common'
import { type DigitMode } from '@/lib/admin-format'
import { listBackups, listSettings, rehearseRestore, runBackup, updateSetting, type ApiBackup, type ApiSetting } from '@/lib/ghost-api'
import { useConfirm } from '@/components/confirm-dialog'
import { ReceiptTestSheet } from '@/components/receipt-test-sheet'
import { RECEIPT_PROFILES, readReceiptProfile, readReceiptWatermark, saveReceiptProfile, saveReceiptWatermark, watermarkOn } from '@/lib/print-profile'
import { applyReceiptPageSize } from '@/lib/print-page'
import { settingLabel } from '@/lib/setting-labels'
import styles from '@/components/admin-settings.module.css'

type Props = {
  token: string; digits: DigitMode; timezone: string; dark: boolean
  onThemeChanged: (dark: boolean) => void
  onPreferencesSaved: (preferences: { digits: DigitMode; timezone: string }) => void
}

/** Server settings (GET/PUT /api/settings, validated by the server within min/max), backups, and local display preferences. */

export function AdminSettings({ token, digits, timezone, dark, onThemeChanged, onPreferencesSaved }: Props) {
  const confirm = useConfirm()
  const [receiptProfile, setReceiptProfile] = useState(() => readReceiptProfile())
  const [receiptWatermark, setReceiptWatermark] = useState(() => readReceiptWatermark())
  const [revision, setRevision] = useState(0)
  const state = useLoad<{ settings: ApiSetting[]; backups: ApiBackup[] }>(async () => {
    const [settings, backups] = await Promise.all([listSettings(token), listBackups(token)])
    return { settings, backups }
  }, [token, revision])
  const [edits, setEdits] = useState<Record<string, string>>({})
  const toast = useToast()
  const [error, setError] = useState('')
  const [errorDetails, setErrorDetails] = useState<string | undefined>()
  const [busy, setBusy] = useState(false)
  const [nextDigits, setNextDigits] = useState<DigitMode>(digits)
  const [saved, setSaved] = useState(false)

  async function run(action: () => Promise<unknown>, done: string) {
    setBusy(true); setError(''); setErrorDetails(undefined)
    try { await action(); toast.success(done); setRevision((r) => r + 1); return true }
    catch (e) { setError(e instanceof Error ? e.message : 'تعذر تنفيذ العملية.'); setErrorDetails(rawErrorDetails(e)); return false }
    finally { setBusy(false) }
  }
  function savePreferences() {
    window.localStorage.setItem('ghost-admin-digits', nextDigits)
    // One venue, one clock: the display timezone is always Cairo and nothing is stored for it.
    window.localStorage.removeItem('ghost-admin-timezone')
    onPreferencesSaved({ digits: nextDigits, timezone: 'Africa/Cairo' })
    setSaved(true)
  }
  const d = state.data
  // Two separate numbers, because a slow backup and a slow check are two different problems.
  const seconds = (ms: number | null) => (ms === null || ms === undefined ? '—' : (ms / 1000).toFixed(1))
  return <div className="admin-page-content" data-testid="settings-page">
    <PageHeader title="الإعدادات" description="إعدادات النظام والنسخ الاحتياطي وتفضيلات العرض." />
    {error && <p role="alert" className="admin-login-error" data-testid="settings-error">{error}</p>}
    {error && <ErrorDetails text={errorDetails} />}
    <Status loading={state.loading} error={state.error} errorDetails={state.errorDetails} />
    {d && <>
      <section className={`ui-card ui-card--padded ${styles.section}`}>
      <h2 className={styles.title}>إعدادات النظام</h2>
      <div className="admin-table-scroll"><table className="admin-data-table admin-settings-table" data-testid="settings-table"><thead><tr><th scope="col">الإعداد</th><th scope="col">الوصف</th><th scope="col">القيمة</th><th scope="col">الحدود</th><th scope="col"><span className="sr-only">إجراءات</span></th></tr></thead>
        <tbody>{d.settings.map((s) => {
          const value = edits[s.key] ?? String(s.value)
          return <tr key={s.key} data-testid="settings-row" data-setting-key={s.key}><td>{settingLabel(s.key)[0]}</td><td>{settingLabel(s.key)[1] || s.description}</td>
            <td><input inputMode="decimal" data-testid={`settings-input-${s.key}`} value={value} onChange={(e) => setEdits({ ...edits, [s.key]: e.target.value })} aria-label={settingLabel(s.key)[0]} /></td>
            <td>{s.min} – {s.max} (الافتراضي {s.default})</td>
            <td><button type="button" data-testid={`settings-save-${s.key}`} disabled={busy || value === String(s.value) || value.trim() === ''} onClick={async () => { if (await confirm({ title: 'تغيير إعداد', message: `تغيير ${settingLabel(s.key)[0]} إلى ${value}؟`, confirmLabel: 'حفظ التغيير' })) void run(() => updateSetting(token, s.key, value.trim()), 'تم حفظ الإعداد.').then((ok) => { if (ok) setEdits((x) => { const n = { ...x }; delete n[s.key]; return n }) }) }}>حفظ</button></td></tr>
        })}</tbody></table></div>
      </section>
      <section className={`ui-card ui-card--padded ${styles.section}`}>
      <h2 className={styles.title}>النسخ الاحتياطي</h2>
      <div className={styles.actions}>
      <button type="button" data-testid="settings-backup-now" disabled={busy} onClick={async () => { if (await confirm({ title: 'نسخة احتياطية', message: 'تشغيل نسخة احتياطية الآن؟ تشمل التحقق من النسخة.', confirmLabel: 'ابدأ النسخة' })) void run(() => runBackup(token), 'تم إنشاء النسخة الاحتياطية.') }}>نسخة احتياطية الآن</button>
      <button type="button" data-testid="settings-backup-rehearse" disabled={busy} onClick={async () => { if (await confirm({ title: 'اختبار الاستعادة', message: 'هنستعيد آخر نسخة على قاعدة تجريبية، نتأكد إنها تفتح وبياناتها سليمة، وبعد كده نمسحها. قاعدة المكان مش هتتلمس.', confirmLabel: 'ابدأ الاختبار' })) void run(() => rehearseRestore(token), 'النسخة اترجعت على قاعدة تجريبية واتأكدت واتمسحت.') }}>اختبار الاستعادة</button>
      </div>
      {d.backups.length === 0 ? <p data-testid="settings-backups-empty">لا توجد نسخ احتياطية بعد.</p> : <div className="admin-table-scroll"><table className="admin-data-table" data-testid="settings-backups-table"><thead><tr><th scope="col">الوقت</th><th scope="col">النوع</th><th scope="col">الحالة</th><th scope="col">الحجم (بايت)</th><th scope="col">استغرق النسخ (ث)</th><th scope="col">استغرق التحقق (ث)</th><th scope="col">تم التحقق</th><th scope="col">ملاحظة</th></tr></thead>
        <tbody>{d.backups.map((b) => <tr key={b.id} data-testid="settings-backup-row"><td>{when(b.createdAt, timezone)}</td><td>{backupTypeLabel(b.type)}</td><td>{backupStatusLabel(b.status)}</td><td>{b.sizeBytes ?? '—'}</td><td>{seconds(b.backupDurationMs)}</td><td>{seconds(b.verifyDurationMs)}</td><td>{b.verifiedAt ? when(b.verifiedAt, timezone) : '—'}</td><td>{backupNoteLabel(b.error ?? b.externalCopy)}</td></tr>)}</tbody></table></div>}
      </section>
    </>}
    <section className={`ui-card ui-card--padded ${styles.section}`}>
    <h2 className={styles.title}>تفضيلات العرض (هذا المتصفح فقط)</h2>
    <div className={styles.row}>
      <label className={`${styles.check} ${styles.check}`}><input type="checkbox" data-testid="settings-theme-dark" checked={dark} onChange={(e) => { onThemeChanged(e.target.checked) }} /> المظهر الداكن</label>
      <label>عرض الأرقام <select data-testid="settings-digits" value={nextDigits} onChange={(e) => { setNextDigits(e.target.value as DigitMode); setSaved(false) }}><option value="western">أرقام إنجليزية · 123</option><option value="arabic">أرقام عربية · ١٢٣</option></select></label>
      <span>المنطقة الزمنية: القاهرة (توقيت مصر)</span>
      <span className={styles.actions}><button type="button" data-testid="settings-preferences-save" onClick={savePreferences}>حفظ التفضيلات</button>{saved && <span role="status"> تم الحفظ.</span>}</span>
    </div>
    </section>
    <section className={`ui-card ui-card--padded ${styles.section}`}>
    <h2 className={styles.title}>طابعة الإيصالات (هذا الجهاز فقط)</h2>
    <p>جرّب كل شكل على الطابعة الحقيقية واطبع إيصالًا تجريبيًا، وبعدين اختر الشكل اللي طلع أحسن. الإيصال التجريبي أرقامه ثابتة ولا يمس أي بيع أو خزينة.</p>
    <label>شكل الإيصال
      <select value={receiptProfile.id} onChange={(e) => setReceiptProfile(saveReceiptProfile(e.target.value))} aria-label="شكل الإيصال" data-testid="settings-receipt-profile">
        {RECEIPT_PROFILES.map((p) => <option key={p.id} value={p.id}>{p.label}</option>)}
      </select>
    </label>{' '}
    <label className="special-price-toggle"><input type="checkbox" checked={receiptWatermark} onChange={(e) => setReceiptWatermark(saveReceiptWatermark(e.target.checked))} /> علامة الشبح الخفيفة خلف الفاتورة (مطبوعة افتراضيًا، ويمكن إطفاؤها لو الطابعة نفّشت الرمادي)</label>{' '}
    <button type="button" data-testid="settings-receipt-print" onClick={() => {
      // The slip is an 80mm roll, not an A4 page: the page size and the chosen profile apply to this print only.
      document.body.classList.add('receipt-printing')
      const restorePageSize = applyReceiptPageSize()
      window.addEventListener('afterprint', () => { document.body.classList.remove('receipt-printing'); restorePageSize() }, { once: true })
      window.print()
    }}>طباعة إيصال تجريبي</button>
    <p>الشكل المختار: {receiptProfile.label} · عرض الطباعة {receiptProfile.widthMm} مم · حجم الخط {receiptProfile.fontPt} · مسافة القطع {receiptProfile.feedMm} مم · العلامة المائية {watermarkOn(receiptProfile, receiptWatermark) ? 'مطبوعة' : 'مطفأة'}</p>
    <ReceiptTestSheet />
    </section>
    <section className={`ui-card ui-card--padded ${styles.section}`}>
    <h2 className={styles.title}>عن البرنامج</h2>
    <div className="admin-login-credit">
      <span>تصميم وتطوير</span>
      <strong>يوسف القاضي</strong>
    </div>
    </section>
  </div>
}
