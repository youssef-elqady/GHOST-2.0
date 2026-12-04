import { amountNumber } from './amount-shape.ts'

/** Reads an amount typed by a person: Arabic digits, the Arabic decimal mark and a comma as the decimal mark are accepted, thousands marks are dropped. NaN when it is not a number. */
export function parseMoney(text: string): number {
  const t = text.trim()
    .replace(/[٠-٩]/g, (d) => String('٠١٢٣٤٥٦٧٨٩'.indexOf(d)))
    .replace(/[۰-۹]/g, (d) => String('۰۱۲۳۴۵۶۷۸۹'.indexOf(d)))
    .replace(/[٬\s]/g, '')
    .replace(/[٫,]/g, '.')
  if (t === '' || !/^\d*\.?\d+$|^\d+\.$/.test(t)) return Number.NaN
  return Number(t)
}

// Same shape as the admin screens (owner, 4 Dec 2026): 100 prints as "100", 12.5 as "12.50". One shared rule.
const EGP = 'ar-EG-u-nu-latn'

/** One display format for amounts on staff screens: Western digits, Egyptian grouping, ج.م suffix.
 *  A negative keeps its minus attached ("-20 ج.م"), never trailing, which bidi would otherwise do. */
export function formatMoney(value: number): string {
  return `${value < 0 ? '\u200E' : ''}${amountNumber(value, EGP)} ج.م`
}
