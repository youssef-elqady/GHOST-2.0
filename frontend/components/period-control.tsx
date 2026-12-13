'use client'

import { DateField } from '@/components/date-field'
import { PERIOD_PRESETS, type PeriodPreset } from '@/lib/period'
import type { DigitMode } from '@/lib/admin-format'
import styles from '@/components/period-control.module.css'

type Props = {
  preset: PeriodPreset
  from: string
  to: string
  timezone: string
  digits: DigitMode
  onPreset: (preset: PeriodPreset) => void
  onFrom: (day: string) => void
  onTo: (day: string) => void
  invalid?: boolean
}

/** One row of small preset buttons, and the two day fields only when the admin picks a custom range. */
export function PeriodControl({ preset, from, to, timezone, digits, onPreset, onFrom, onTo, invalid }: Props) {
  return <div className={`no-print ${styles.row}`} data-testid="period-control">
    <div className={styles.presets} role="group" aria-label="الفترة">
      {PERIOD_PRESETS.map((item) => <button
        key={item.key}
        type="button"
        className={`${styles.preset}${preset === item.key ? ' is-active' : ''}`}
        aria-pressed={preset === item.key}
        data-testid={`period-${item.key}`}
        onClick={() => onPreset(item.key)}
      >{item.label}</button>)}
    </div>
    {preset === 'custom' && <div className={styles.custom}>
      <DateField label="من" value={from} timezone={timezone} digits={digits} onChange={onFrom} />
      <DateField label="إلى" value={to} timezone={timezone} digits={digits} onChange={onTo} />
    </div>}
    {invalid && <span role="alert" className="admin-login-error">اختر فترة صحيحة.</span>}
  </div>
}
