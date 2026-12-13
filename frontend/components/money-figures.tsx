'use client'

import Link from 'next/link'
import { formatCurrency, type DigitMode } from '@/lib/admin-format'
import styles from '@/components/money-figures.module.css'

export type MoneyFigure = {
  key: 'revenue' | 'expenses' | 'withdrawals' | 'drawer'
  label: string
  value: number | null
  href: string
  /** Shown under the drawer figure only: a balance reads as "now", never as a period total. */
  note?: string
}

type Props = { figures: MoneyFigure[]; digits: DigitMode; loading?: boolean }

/**
 * The four figures the money screens open on (owner, 13 Dec 2026): revenue, expenses, withdrawals and the drawer. One row,
 * nothing competing with it, and each figure carries a small arrow to the page that explains it.
 */
export function MoneyFigures({ figures, digits, loading }: Props) {
  return <div className={styles.row} data-testid="money-figures">
    {figures.map((figure) => <div key={figure.key} className={styles.figure} data-testid={`money-figure-${figure.key}`}>
      <span className={styles.label}>{figure.label}</span>
      <span className={`${styles.value} admin-mono`}>{loading ? '…' : figure.value === null ? '—' : formatCurrency(figure.value, digits)}</span>
      {figure.note && <span className={styles.note}>{figure.note}</span>}
      <Link className={styles.arrow} href={figure.href} aria-label={`تفاصيل ${figure.label}`} data-testid={`money-figure-${figure.key}-open`}>←</Link>
    </div>)}
  </div>
}
