/**
 * One amount shape for every screen (owner, 4 Dec 2026): a whole amount prints without the two zeros ("100 ج.م"), and a
 * fraction keeps its two decimals ("12.50 ج.م"). Calculation stays at two decimals everywhere; this is display only.
 * Admin and staff screens both come through here, so they cannot drift apart again.
 */
const formats = new Map<string, Intl.NumberFormat>()

export function amountNumber(value: number, locale = 'en-US'): string {
  // Round first so a float artefact (12.499999999) never decides whether the zeros show.
  const v = Number.isFinite(value) ? Math.round(value * 100) / 100 : 0
  const whole = Number.isInteger(v)
  const key = `${locale}|${whole ? 'whole' : 'fraction'}`
  let format = formats.get(key)
  if (!format) {
    format = new Intl.NumberFormat(locale, whole ? { maximumFractionDigits: 2 } : { minimumFractionDigits: 2, maximumFractionDigits: 2 })
    formats.set(key, format)
  }
  return format.format(v)
}
