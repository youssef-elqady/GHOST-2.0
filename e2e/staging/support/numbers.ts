import { appendFileSync } from 'node:fs'
import { venueWindow, windowProblems } from './venue-window.mts'

/**
 * Every money figure the acceptance run checks is recorded three ways: what the screen said, what the API said, and
 * what the database said (the workflow reads the database with sqlcmd after the suite and appends its own lines).
 *
 * The file is the comparison: the report job fails when one name carries two different values, so a screen that
 * agrees with itself but not with the database cannot pass as accepted.
 */
export type Source = 'ui' | 'api' | 'sql'

/**
 * What kind of proof a figure needs.
 *
 * core  - a headline money figure of the period. It must be read from the screen, from the API and from the database,
 *         and the three must agree. Anything less is not accepted, and the report says so.
 * extra - a figure whose proof is its own assertion in the step that produced it (a ledger row, a stock count, an
 *         expected cash), recorded here so the report can print it beside the source that proved it. It is never
 *         counted as a headline figure and never stands in for one.
 */
/**
 * core: every source must carry it and they must agree, or the run fails.
 * extra: printed with the sources that carried it; proven by its own step's assertion.
 * diverge: the two sources define the figure differently, so it is printed with both readings and a difference is
 *          reported as NOT PROVEN - never a failure, and never a pass.
 */
export type Kind = 'core' | 'extra' | 'diverge'

export function record(name: string, source: Source, value: number, kind: Kind = 'extra') {
  // A figure that is not a finite number is not evidence, and writing it would put "null" or "NaN" in the file for the
  // report to print as if it were a reading. The run stops here instead.
  if (typeof value !== 'number' || !Number.isFinite(value)) {
    throw new Error(`figure ${name}/${source} is not a finite number: ${String(value)}`)
  }
  // Money is a whole number of piasters. Anything else is a rounding accident the report would compare as if it were a
  // price, so it is refused where it is recorded rather than argued about later.
  if (Math.abs(value * 100 - Math.round(value * 100)) > 1e-6) {
    throw new Error(`figure ${name}/${source} is not a whole number of piasters: ${value}`)
  }
  appendFileSync('staging-numbers.jsonl', JSON.stringify({ name, source, value: Math.round(value * 100) / 100, kind }) + '\n')
}

/**
 * The window every source reads: the same two instants for the screen, the API and the database.
 *
 * The workflow publishes it, and this reads it back - but only after checking that the pair really is one Cairo day,
 * end excluded. The fallback is the venue's day computed here, not "now plus or minus a day": a window guessed from
 * the runner's clock is a window that can straddle two venue days and compare one day's money against another's.
 */
export const window = () => {
  const envFrom = process.env.STAGING_FROM ?? ''
  const envTo = process.env.STAGING_TO ?? ''
  if (envFrom === '' && envTo === '') return { from: venueWindow().from, to: venueWindow().to }
  const problems = windowProblems(envFrom, envTo)
  if (problems.length > 0) throw new Error(`the run's window is not one Cairo day: ${problems.join('; ')}`)
  return { from: envFrom, to: envTo }
}

/**
 * The figure as the screen prints it, back to a number. The venue prints Arabic-Indic digits when the owner asks for
 * them, with the currency and thousands separators around them, so the text is normalised before it is compared: what
 * is being checked is the number the owner reads, not the way it is written.
 */
export function moneyFromText(text: string): number {
  const ascii = text
    .replace(/[\u0660-\u0669]/g, (d) => String('٠١٢٣٤٥٦٧٨٩'.indexOf(d)))
    .replace(/[\u06F0-\u06F9]/g, (d) => String('۰۱۲۳۴۵۶۷۸۹'.indexOf(d)))
    // The minus the venue prints is not always the ASCII one, and a dash read as nothing turns -20 into 20.
    .replace(/[\u2212\u2013\u2014]/g, '-')
    // The Arabic decimal separator is a decimal point, not decoration: stripping it turned 123.45 into 12345.
    .replace(/\u066B/g, '.')
    .replace(/[\u066C\u061C\u200E\u200F\u00A0]/g, '')
    // Thousands separators are grouping, not digits: removed before the figure is picked out, or "1,200.00" reads as 1.
    .replace(/[,\u066C]/g, '')
  // The figure itself: an optional minus, digits, and at most one decimal group. Everything around it is currency text -
  // "ج.م 50.50" carries a dot that is not a decimal point, and stripping to digits and dots turned it into ".50.50".
  const match = ascii.match(/-?\d+(?:\.\d+)?/)
  // A cell with no digits is a cell with no figure. It used to read as zero, which is a value nobody printed - the
  // worst kind of wrong in a money check, because zero looks like a real answer.
  if (match === null) throw new Error(`not a money figure: ${JSON.stringify(text)} - a cell with no digits is not zero`)
  const value = Number(match[0])
  if (!Number.isFinite(value)) throw new Error(`not a money figure: ${JSON.stringify(text)}`)
  return Math.round(value * 100) / 100
}
