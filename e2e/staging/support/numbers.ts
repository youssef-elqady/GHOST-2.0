import { appendFileSync } from 'node:fs'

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
  appendFileSync('staging-numbers.jsonl', JSON.stringify({ name, source, value: Math.round(value * 100) / 100, kind }) + '\n')
}

/** The window every source reads: the same two instants for the screen, the API and the database. */
export const window = () => ({
  from: process.env.STAGING_FROM ?? new Date(Date.now() - 24 * 3600 * 1000).toISOString(),
  to: process.env.STAGING_TO ?? new Date(Date.now() + 24 * 3600 * 1000).toISOString(),
})

/**
 * The figure as the screen prints it, back to a number. The venue prints Arabic-Indic digits when the owner asks for
 * them, with the currency and thousands separators around them, so the text is normalised before it is compared: what
 * is being checked is the number the owner reads, not the way it is written.
 */
export function moneyFromText(text: string): number {
  const western = text.replace(/[\u0660-\u0669]/g, (d) => String('٠١٢٣٤٥٦٧٨٩'.indexOf(d)))
  const cleaned = western.replace(/[^0-9.\-]/g, '')
  const value = Number(cleaned)
  if (!Number.isFinite(value)) throw new Error(`not a money figure: ${JSON.stringify(text)}`)
  return Math.round(value * 100) / 100
}
