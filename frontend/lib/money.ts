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

// Amounts are always shown with two decimals (his standing rule): 12.5 prints as 12.50, never 12.5.
const egpFormat = new Intl.NumberFormat('ar-EG-u-nu-latn', { minimumFractionDigits: 2, maximumFractionDigits: 2 })

/** One display format for amounts on staff screens: Western digits, Egyptian grouping, ج.م suffix. */
export function formatMoney(value: number): string {
  // Round first so a float artefact (12.499999999) never prints as 12.50 or 12.49 by accident.
  return `${egpFormat.format(Math.round((Number.isFinite(value) ? value : 0) * 100) / 100)} ج.م`
}
