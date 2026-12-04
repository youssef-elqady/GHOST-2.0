'use client'

import { dayInstant, formatDay, formatMonth } from '@/lib/dates'
import type { DigitMode } from '@/lib/admin-format'

type Common = {
  label?: string
  timezone?: string
  digits?: DigitMode
  ariaLabel?: string
  className?: string
}

/**
 * A date input the venue PC cannot restyle (owner, 4 Dec 2026).
 *
 * Chrome draws a native date field in the *browser's* UI language, so the same control read "mm/dd/yyyy" in the audit
 * sandbox and "يوم/شهر/سنة" on an Arabic Windows PC. The input carries an explicit `lang="ar-EG"` so the mask is the
 * same everywhere, and the app's own formatted day sits under it, so what the cashier reads never depends on Windows.
 */
export function DateField({ label, value, onChange, timezone = 'Africa/Cairo', digits = 'western', ariaLabel, className }: Common & { value: string; onChange: (ymd: string) => void }) {
  return (
    <span className={`date-field${className ? ` ${className}` : ''}`}>
      {label ? <span className="date-field-label">{label}</span> : null}
      <input type="date" lang="ar-EG" value={value} aria-label={ariaLabel ?? label} onChange={(event) => onChange(event.target.value)} />
      <span className="date-field-echo">{value ? formatDay(dayInstant(value), timezone, digits) : 'لم يُحدد'}</span>
    </span>
  )
}

/** The same treatment for the month picker: fixed mask, and the month spelled out underneath. */
export function MonthField({ label, value, onChange, digits = 'western', ariaLabel, className }: Common & { value: string; onChange: (ym: string) => void }) {
  return (
    <span className={`date-field${className ? ` ${className}` : ''}`}>
      {label ? <span className="date-field-label">{label}</span> : null}
      <input type="month" lang="ar-EG" value={value} aria-label={ariaLabel ?? label} onChange={(event) => onChange(event.target.value)} />
      <span className="date-field-echo">{value ? formatMonth(value, digits) : 'لم يُحدد'}</span>
    </span>
  )
}
