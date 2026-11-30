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

const egpFormat = new Intl.NumberFormat('ar-EG-u-nu-latn')

/** One display format for amounts on staff screens: Western digits, Egyptian grouping, ج.م suffix. */
export function formatMoney(value: number): string {
  return `${egpFormat.format(value)} ج.م`
}
