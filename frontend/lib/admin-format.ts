export type DigitMode = 'western' | 'arabic'

const westernToArabic = (value: string) => value.replace(/[0-9]/g, (digit) => '٠١٢٣٤٥٦٧٨٩'[Number(digit)]).replaceAll(',', '٬').replaceAll('.', '٫')
const arabicToWestern = (value: string) => value.replace(/[٠-٩]/g, (digit) => String('٠١٢٣٤٥٦٧٨٩'.indexOf(digit))).replace(/[٬،]/g, ',').replaceAll('٫', '.')

const nf0 = new Intl.NumberFormat('en-US')
const nf2 = new Intl.NumberFormat('en-US', { maximumFractionDigits: 2 })
// Owner, 4 Dec 2026: a whole amount shows without the two zeros (100 ج.م), and a fraction keeps its two decimals (12.50 ج.م).
const nf2Fraction = new Intl.NumberFormat('en-US', { minimumFractionDigits: 2, maximumFractionDigits: 2 })
export function formatDigits(value: string | number, mode: DigitMode = 'western') {
  const text = typeof value === 'number' ? nf0.format(value) : value
  return mode === 'arabic' ? westernToArabic(text) : arabicToWestern(text)
}

export function formatCurrency(value: number, mode: DigitMode = 'western') {
  const whole = Number.isFinite(value) && Number.isInteger(value)
  const formatted = (whole ? nf2 : nf2Fraction).format(value)
  return `${formatDigits(formatted, mode)} ج.م`
}

export function formatDate(value: string, timezone: string, mode: DigitMode = 'western') {
  const date = new Date(`${value}T12:00:00Z`)
  if (Number.isNaN(date.getTime())) return formatDigits(value, mode)
  const locale = mode === 'arabic' ? 'ar-EG' : 'ar-EG-u-nu-latn'
  return new Intl.DateTimeFormat(locale, { day: 'numeric', month: 'short', year: 'numeric', timeZone: timezone }).format(date)
}

/** Calendar day (y, m 1-12, d) of an instant in the business timezone. */
export function zonedYmd(at: Date, timezone: string) {
  const p = new Intl.DateTimeFormat('en-CA', { timeZone: timezone, year: 'numeric', month: '2-digit', day: '2-digit' }).formatToParts(at)
  const g = (t: string) => Number(p.find((x) => x.type === t)?.value)
  return { y: g('year'), m: g('month'), d: g('day') }
}

/** The instant at which the given calendar day starts in the business timezone (day may overflow, e.g. d + 1). */
export function zonedMidnight(y: number, m: number, d: number, timezone: string): Date {
  const guess = Date.UTC(y, m - 1, d)
  const parts = new Intl.DateTimeFormat('en-US', { timeZone: timezone, hourCycle: 'h23', year: 'numeric', month: 'numeric', day: 'numeric', hour: 'numeric', minute: 'numeric', second: 'numeric' }).formatToParts(new Date(guess))
  const g = (t: string) => Number(parts.find((x) => x.type === t)?.value)
  const asZoned = Date.UTC(g('year'), g('month') - 1, g('day'), g('hour'), g('minute'), g('second'))
  const first = new Date(guess - (asZoned - guess))
  // One correction pass for a daylight-saving change between the guess and the real midnight.
  const parts2 = new Intl.DateTimeFormat('en-US', { timeZone: timezone, hourCycle: 'h23', year: 'numeric', month: 'numeric', day: 'numeric', hour: 'numeric', minute: 'numeric', second: 'numeric' }).formatToParts(first)
  const g2 = (t: string) => Number(parts2.find((x) => x.type === t)?.value)
  const back = Date.UTC(g2('year'), g2('month') - 1, g2('day'), g2('hour'), g2('minute'), g2('second'))
  return new Date(first.getTime() - (back - guess))
}

/** Today's calendar date in the business timezone as YYYY-MM-DD. */
export function todayYmd(timezone: string, at: Date = new Date()) {
  const { y, m, d } = zonedYmd(at, timezone)
  return `${y}-${String(m).padStart(2, '0')}-${String(d).padStart(2, '0')}`
}
