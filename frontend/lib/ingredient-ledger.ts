import { zonedMidnight } from './admin-format.ts'

/** The ingredient movement ledger, in the words the owner reads it by (4 Dec 2026). Pure helpers: the screen only draws them. */
export type LedgerKind = 'Delivery' | 'SaleDeduction' | 'StaffUse' | 'Adjustment'

export const ledgerKindLabel = (kind: string): string =>
  kind === 'Delivery' ? 'توريد'
    : kind === 'SaleDeduction' ? 'خصم من بيع'
      : kind === 'StaffUse' ? 'استهلاك موظف'
        : 'تسوية'

/** What the reference column says: a number the owner can look up, or the reason written with the movement. */
export function ledgerReference(referenceKind: string, reference: string): string {
  if (referenceKind === 'Sale') return `فاتورة بيع ${reference}`
  if (referenceKind === 'Invoice') return `فاتورة توريد ${reference}`
  if (referenceKind === 'Supplier') return `مورد: ${reference}`
  const rejected = /^Receipt rejected: (.*)$/.exec(reference)
  if (rejected) return `رفض إيصال: ${rejected[1]}`
  if (reference === 'Stock receipt') return 'توريد مخزون'
  if (reference === 'Staff consumption') return 'استهلاك موظف'
  return reference
}

/** Signed so a person sees direction at a glance: +5000 in, -250 out. */
export function signedQuantity(value: number, format: (n: number) => string): string {
  return `${value > 0 ? '+' : value < 0 ? '-' : ''}${format(Math.abs(value))}`
}

/** `from` and `to` are calendar days (YYYY-MM-DD) in the business timezone. The server wants [start of from, start of the day after to). */
export function ledgerRange(from: string, to: string, timezone: string): { from?: string; to?: string; invalid: boolean } {
  const parse = (day: string) => /^(\d{4})-(\d{2})-(\d{2})$/.exec(day)
  const a = from ? parse(from) : null
  const b = to ? parse(to) : null
  if ((from && !a) || (to && !b)) return { invalid: true }
  if (from && to && to < from) return { invalid: true }
  return {
    invalid: false,
    from: a ? zonedMidnight(Number(a[1]), Number(a[2]), Number(a[3]), timezone).toISOString() : undefined,
    to: b ? zonedMidnight(Number(b[1]), Number(b[2]), Number(b[3]) + 1, timezone).toISOString() : undefined,
  }
}
