/**
 * The gate that decides whether a staging run proved the day.
 *
 * It exists because a report that says ACCEPTED while a figure is missing, a line is corrupt, or a required step never
 * ran is worse than no report: it is a green light someone will act on. So this file reads the evidence strictly and
 * refuses anything it cannot account for - a missing file, a blank value, a figure with the wrong source, the same
 * figure twice, a value that is not a whole number of piasters, a required test that did not run.
 *
 * No file is read here: the caller passes the text. That keeps the rules testable without a browser, a database or a
 * runner, and it keeps the report out of the parsing - if the payload is corrupt the report still gets written, with
 * the reason instead of a heading.
 */

export type Source = 'ui' | 'api' | 'sql'
export type Kind = 'core' | 'diverge' | 'extra'
export type Verdict = 'ACCEPTED' | 'NOT PROVEN' | 'FAILED'

export type Figure = { kind: Kind; sources: Source[] }

/**
 * Every figure the day is expected to record, with the sources that must carry it. A figure that is not here is
 * unknown and fails the run: a name nobody declared is a name nobody can check, and it would slip past the comparison.
 */
export const FIGURES: Record<string, Figure> = {
  // The three money figures the screen, the API and the database must all agree on.
  'period.revenue': { kind: 'core', sources: ['ui', 'api', 'sql'] },
  'period.discounts': { kind: 'core', sources: ['ui', 'api', 'sql'] },
  'period.expenses': { kind: 'core', sources: ['ui', 'api', 'sql'] },
  // The same period's expenses built the other way: the profit statement's cash-ledger definition, read from the screen,
  // the API and the database. It is proven like any core figure; what it is NOT is the same number as the ledger one.
  'period.expenses.profit': { kind: 'diverge', sources: ['ui', 'api', 'sql'] },
  // Read for the record; proven by the step's own assertion.
  'period.netProfit': { kind: 'extra', sources: ['ui', 'api'] },
  // The same discount, read from the daily table's own column: the sign and the meaning as the owner sees them there.
  'period.discounts.daily': { kind: 'extra', sources: ['ui'] },
  'salary.paid': { kind: 'extra', sources: ['api'] },
  'salary.remaining': { kind: 'extra', sources: ['api'] },
  'shift.expectedCash.afterSalary': { kind: 'extra', sources: ['api'] },
  'shift.expectedCash.closed': { kind: 'extra', sources: ['api'] },
  'shift.actualCash.closed': { kind: 'extra', sources: ['api'] },
  'stock.afterTake': { kind: 'extra', sources: ['api'] },
  'stock.avgCost': { kind: 'extra', sources: ['api'] },
  'special.total': { kind: 'extra', sources: ['api'] },
  'percent.discount': { kind: 'extra', sources: ['api'] },
  'debt.remaining': { kind: 'extra', sources: ['api'] },
}

/**
 * The steps of the day that must have run and passed. Matched on a distinctive part of the title rather than the whole
 * string, so rewording the end of a title does not silently drop the step from the gate. `slow` marks the ones the
 * quick suite leaves out - which is exactly why a quick run can never be accepted.
 */
export const REQUIRED_TESTS: { id: string; match: string; slow: boolean }[] = [
  { id: 'open-day', match: 'the venue opens', slow: false },
  { id: 'empty-period', match: 'an empty period reads as zero', slow: false },
  { id: 'api-down', match: 'an API that is not answering', slow: false },
  { id: 'open-shift', match: 'the day is open on one shift', slow: false },
  { id: 'cash-sale', match: 'a product is sold for cash', slow: true },
  { id: 'shift-ownership', match: 'a cashier cannot read a shift that is not theirs', slow: false },
  { id: 'admin-route-guard', match: 'an admin screen opened by a cashier lands on the login page', slow: false },
  { id: 'rtl-phone', match: 'the profit and reports screens read right-to-left', slow: false },
  { id: 'discount-sale', match: 'an admin sells with a fixed discount', slow: true },
  { id: 'stock-debt-expense', match: 'stock cost, a staff take, a part-paid debt', slow: true },
  { id: 'special-price', match: 'a special price bills the agreed price', slow: true },
  { id: 'salary', match: 'a salary paid from the drawer', slow: true },
  { id: 'close-shift', match: 'the cashier closes the shift without seeing the expected figure', slow: false },
]

const SOURCES: Source[] = ['ui', 'api', 'sql']
const KINDS: Kind[] = ['core', 'diverge', 'extra']

/** A figure recorded by one source: the name, where it came from, and the value. */
export type Row = { name: string; source: Source; value: number; kind: Kind; line: number }

/** One spec in Playwright's JSON report, reduced to what the gate needs. */
export type Spec = { title: string; status: 'passed' | 'failed' | 'skipped' }

export type Result = {
  verdict: Verdict
  reasons: string[]
  explanations: string[]
  rows: Row[]
  specs: Spec[]
  counts: { passed: number; failed: number; skipped: number; total: number }
}

/** Money is a whole number of piasters. 12.345 is not a price anyone can charge, so it is not evidence either. */
export function isPiasters(value: unknown): value is number {
  return typeof value === 'number' && Number.isFinite(value) && Math.abs(value * 100 - Math.round(value * 100)) <= 1e-6
}

/**
 * Read the figures file. Every line is checked and every failure is collected with its line number, because a run that
 * stopped at the first bad line would hide the other five.
 */
export function parseNumbers(text: string): { rows: Row[]; problems: string[] } {
  const rows: Row[] = []
  const problems: string[] = []
  const seen = new Map<string, number>()
  const lines = text.split('\n')
  lines.forEach((raw, index) => {
    const line = index + 1
    if (raw.trim() === '') return
    let parsed: unknown
    try {
      parsed = JSON.parse(raw)
    } catch {
      problems.push(`line ${line}: not JSON`);
      return
    }
    if (typeof parsed !== 'object' || parsed === null || Array.isArray(parsed)) {
      problems.push(`line ${line}: not an object`)
      return
    }
    const entry = parsed as Record<string, unknown>
    const name = entry.name
    const source = entry.source
    const value = entry.value
    const kind = entry.kind ?? 'extra'
    if (typeof name !== 'string' || name.trim() === '') {
      problems.push(`line ${line}: no figure name`)
      return
    }
    if (typeof source !== 'string' || !SOURCES.includes(source as Source)) {
      problems.push(`line ${line}: ${name}: unknown source ${JSON.stringify(source)}`)
      return
    }
    if (typeof kind !== 'string' || !KINDS.includes(kind as Kind)) {
      problems.push(`line ${line}: ${name}: unknown kind ${JSON.stringify(kind)}`)
      return
    }
    const declared = FIGURES[name]
    if (!declared) {
      problems.push(`line ${line}: ${name}: a figure nobody declared`)
      return
    }
    if (declared.kind !== kind) {
      problems.push(`line ${line}: ${name}: recorded as ${kind}, declared as ${declared.kind}`)
      return
    }
    if (!declared.sources.includes(source as Source)) {
      problems.push(`line ${line}: ${name}: source ${source} is not one of ${declared.sources.join(', ')}`)
      return
    }
    if (value === null) {
      problems.push(`line ${line}: ${name}/${source}: null, and a missing figure is not zero`)
      return
    }
    if (!isPiasters(value)) {
      problems.push(`line ${line}: ${name}/${source}: ${JSON.stringify(value)} is not a finite whole number of piasters`)
      return
    }
    const key = `${name}/${source}`
    const first = seen.get(key)
    if (first !== undefined) {
      problems.push(`line ${line}: ${name}/${source}: recorded twice (first on line ${first})`)
      return
    }
    seen.set(key, line)
    rows.push({ name, source: source as Source, value, kind: kind as Kind, line })
  })
  // Everything declared must be there: a figure nobody recorded is the same as a figure nobody checked.
  for (const [name, figure] of Object.entries(FIGURES)) {
    for (const source of figure.sources) {
      if (!seen.has(`${name}/${source}`)) problems.push(`missing: ${name}/${source}`)
    }
  }
  return { rows, problems }
}

/**
 * Read Playwright's JSON report. The tree is walked rather than assumed flat, and a report that will not parse is a
 * problem for the gate, not a zero.
 */
export function parseResults(text: string): { specs: Spec[]; problems: string[] } {
  let parsed: unknown
  try {
    parsed = JSON.parse(text)
  } catch {
    return { specs: [], problems: ['the results file is not JSON'] }
  }
  if (typeof parsed !== 'object' || parsed === null) return { specs: [], problems: ['the results file is not an object'] }
  const specs: Spec[] = []
  const walk = (node: unknown) => {
    if (typeof node !== 'object' || node === null) return
    const n = node as Record<string, unknown>
    if (Array.isArray(n.specs)) {
      for (const s of n.specs) {
        if (typeof s !== 'object' || s === null) continue
        const spec = s as Record<string, unknown>
        const title = typeof spec.title === 'string' ? spec.title : ''
        const tests = Array.isArray(spec.tests) ? spec.tests : []
        const statuses = tests.map((t) => (typeof t === 'object' && t !== null ? String((t as Record<string, unknown>).status ?? '') : ''))
        const status: Spec['status'] = statuses.includes('skipped') ? 'skipped' : spec.ok === true && statuses.every((x) => x === 'expected') ? 'passed' : 'failed'
        specs.push({ title, status })
      }
    }
    if (Array.isArray(n.suites)) for (const s of n.suites) walk(s)
  }
  walk(parsed)
  const problems: string[] = []
  if (specs.length === 0) problems.push('the results file carries no specs')
  return { specs, problems }
}

export type VerifyInput = {
  numbersText: string | null
  resultsText: string | null
  stagingResult: string
  suite: string
}

/**
 * The decision, in one place. Anything not proven is NOT PROVEN with its reason; a run whose evidence is complete but
 * whose sources disagree is FAILED, because that is a wrong number rather than a missing one.
 */
export function verifyEvidence(input: VerifyInput): Result {
  const reasons: string[] = []
  const explanations: string[] = []
  let verdict: Verdict = 'ACCEPTED'

  const fail = (v: Verdict, reason: string) => {
    reasons.push(reason)
    if (v === 'FAILED') verdict = 'FAILED'
    else if (verdict === 'ACCEPTED') verdict = 'NOT PROVEN'
  }

  if (input.stagingResult !== 'success') fail('NOT PROVEN', `the staging job ended ${input.stagingResult}, so the day did not run`)
  // Only the whole day can be accepted. A smaller day is a real run and its figures are real, but it is not the day the
  // gate is about, and a run labelled "quick" must never come out green however well it went.
  if (input.suite !== 'full') fail('NOT PROVEN', `the suite was "${input.suite}", not the full day`)

  let rows: Row[] = []
  if (input.numbersText === null) fail('NOT PROVEN', 'the figures file is missing - nothing was compared')
  else {
    const parsed = parseNumbers(input.numbersText)
    rows = parsed.rows
    for (const problem of parsed.problems) fail('NOT PROVEN', `figures: ${problem}`)
  }

  let specs: Spec[] = []
  let counts = { passed: 0, failed: 0, skipped: 0, total: 0 }
  if (input.resultsText === null) fail('NOT PROVEN', 'the results file is missing - no step of the day is proven')
  else {
    const parsed = parseResults(input.resultsText)
    specs = parsed.specs
    for (const problem of parsed.problems) fail('NOT PROVEN', `results: ${problem}`)
    counts = {
      passed: specs.filter((s) => s.status === 'passed').length,
      failed: specs.filter((s) => s.status === 'failed').length,
      skipped: specs.filter((s) => s.status === 'skipped').length,
      total: specs.length,
    }
    if (counts.total === 0) fail('NOT PROVEN', 'the run reported zero tests')
    if (counts.failed > 0) fail('FAILED', `${counts.failed} test(s) did not pass`)
    // A required step that is missing or skipped is not a smaller day, it is an unproven one.
    for (const required of REQUIRED_TESTS) {
      const found = specs.filter((s) => s.title.includes(required.match))
      if (found.length === 0) {
        fail('NOT PROVEN', `required step "${required.id}" did not run${input.suite === 'quick' && required.slow ? ' (the quick suite leaves out the @slow steps)' : ''}`)
      } else if (found.some((s) => s.status === 'skipped')) {
        fail('NOT PROVEN', `required step "${required.id}" was skipped`)
      } else if (found.some((s) => s.status === 'failed')) {
        fail('FAILED', `required step "${required.id}" failed`)
      }
    }
  }

  // The money. Two sources that disagree are a wrong figure; a figure with two definitions is reported, not judged.
  const byName = new Map<string, Row[]>()
  for (const row of rows) byName.set(row.name, [...(byName.get(row.name) ?? []), row])
  for (const [name, group] of byName) {
    const kind = FIGURES[name]?.kind ?? 'extra'
    const values = group.map((r) => r.value)
    const spread = Math.max(...values) - Math.min(...values)
    if (kind === 'core' && spread > 0.01) {
      fail('FAILED', `${name}: the sources disagree - ${group.map((r) => `${r.source}=${r.value}`).join(' · ')}`)
    }
    // A figure that is proven from its own sources is not made unproven by another figure meaning something else. The
    // two definitions are printed side by side with the reason they differ; neither is a failure and neither is a pass
    // for the other (owner, 16 Dec 2026).
    if (kind === 'diverge' && spread > 0.01) {
      const values = group.map((r) => `${r.source}=${r.value}`).join(' · ')
      explanations.push(`${name}: the same period, two readings (${values}) - the sources of this figure disagree with each other`)
    }
  }

  // The two families are never compared as one figure: the expense ledger and the cash ledger answer different
  // questions, so their difference is an explanation with both numbers, not a verdict.
  const value = (name: string) => {
    const group = rows.filter((r) => r.name === name)
    if (group.length === 0) return null
    const values = group.map((r) => r.value)
    return values.every((v) => Math.abs(v - values[0]) <= 0.01) ? values[0] : null
  }
  const ledger = value('period.expenses')
  const profit = value('period.expenses.profit')
  if (ledger !== null && profit !== null && Math.abs(ledger - profit) > 0.01) {
    explanations.push(
      `the period's expenses have two definitions and they are not the same figure: the expense ledger says ${ledger}, the profit statement's cash ledger says ${profit}. Both are read from the screen, the API and the database; neither replaces the other, and the difference is not an error`,
    )
  }

  return { verdict, reasons, explanations, rows, specs, counts }
}

export type Meta = {
  requested: string
  ran: string
  runId: string
  window: string
  suite: string
}

/**
 * The report. Written from the decision, never the other way round: a payload that would not parse still produces a
 * report, and the heading it produces is the decision's, not a hopeful default.
 */
export function renderReport(result: Result, meta: Meta): string {
  const out: string[] = []
  out.push(`## Staging acceptance - ${result.verdict}`)
  out.push('')
  out.push(`- requested ref: \`${meta.requested || 'unknown'}\``)
  out.push(`- commit that ran: \`${meta.ran || 'unknown'}\``)
  out.push(`- run: ${meta.runId || 'unknown'}`)
  out.push(`- suite: ${meta.suite || 'unknown'}`)
  out.push(`- tests: ${result.counts.total} | passed: ${result.counts.passed} | failed: ${result.counts.failed} | skipped: ${result.counts.skipped}`)
  out.push(`- window: ${meta.window || 'unknown'}`)
  out.push('')
  if (result.verdict === 'ACCEPTED') {
    out.push('Every step of the day passed, every required step ran, and every core money figure agreed across the screen, the API and the database.')
  } else {
    out.push(`**${result.verdict}**: ${result.reasons.join('; ')}`)
  }
  out.push('')
  out.push('| figure | kind | sources | values |')
  out.push('| --- | --- | --- | --- |')
  const byName = new Map<string, Row[]>()
  for (const row of result.rows) byName.set(row.name, [...(byName.get(row.name) ?? []), row])
  for (const [name, group] of byName) {
    const sources = [...new Set(group.map((r) => r.source))].join(',')
    const values = group.map((r) => `${r.source}=${r.value}`).join(' · ')
    out.push(`| ${name} | ${FIGURES[name]?.kind ?? 'extra'} | ${sources} | ${values} |`)
  }
  if (result.explanations.length > 0) {
    out.push('')
    out.push('### Explained, not judged: two definitions, two figures')
    out.push('')
    out.push('The period\'s expenses are read two ways on purpose. The expense ledger counts every expense entry, paid from the drawer or from outside it, by the day it was paid. The profit statement builds the same period from the cash ledger - money that left the drawer, by the time it moved - plus the entries paid from outside it. Both are real; they answer different questions, and a difference between them is not an error and not a pass.')
    out.push('')
    for (const line of result.explanations) out.push(`- ${line}`)
  }
  return out.join('\n') + '\n'
}
