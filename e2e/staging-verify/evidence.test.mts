/**
 * The gate's own tests. Each case is a run whose evidence is wrong in one specific way, and what the report must say
 * about it. These are the cases that used to pass as ACCEPTED or crash the job: a missing figure, a blank value, a
 * corrupt file, a step that never ran.
 */
import { test } from 'node:test'
import assert from 'node:assert/strict'
import { FIGURES, REQUIRED_TESTS, renderReport, verifyEvidence } from '../staging/support/evidence.mts'

type Row = { name: string; source: string; value: unknown; kind?: string }
type Spec = { title: string; status: 'passed' | 'failed' | 'skipped' }

const row = (name: string, source: string): Row => {
  const figure = FIGURES[name]
  const value = figure.kind === 'core' ? 100 : figure.kind === 'diverge' ? 30 : 5
  return { name, source, value, kind: figure.kind }
}

/** A run with nothing wrong with it: every declared figure from every declared source, every required step passed. */
const good = () => {
  const rows: Row[] = []
  for (const [name, figure] of Object.entries(FIGURES)) for (const source of figure.sources) rows.push(row(name, source))
  return {
    rows,
    numbersText: rows.map((r) => JSON.stringify(r)).join('\n') + '\n',
    resultsText: results(REQUIRED_TESTS.map((r) => ({ title: r.match, status: 'passed' as const }))),
    stagingResult: 'success',
    suite: 'full',
  }
}

const results = (specs: Spec[]) =>
  JSON.stringify({
    stats: { expected: specs.filter((s) => s.status === 'passed').length, unexpected: specs.filter((s) => s.status === 'failed').length, skipped: specs.filter((s) => s.status === 'skipped').length },
    suites: [
      {
        title: 'root',
        specs: specs.map((s) => ({ title: s.title, ok: s.status === 'passed', tests: [{ status: s.status === 'passed' ? 'expected' : s.status === 'skipped' ? 'skipped' : 'unexpected' }] })),
        suites: [],
      },
    ],
  })

const says = (reasons: string[], fragment: string) => {
  assert.ok(reasons.some((r) => r.includes(fragment)), `expected a reason containing "${fragment}", got: ${JSON.stringify(reasons, null, 2)}`)
}

test('a complete run is ACCEPTED with no reasons', () => {
  const input = good()
  const result = verifyEvidence(input)
  assert.deepEqual(result.reasons, [])
  assert.equal(result.verdict, 'ACCEPTED')
  assert.equal(result.counts.total, REQUIRED_TESTS.length)
  assert.match(renderReport(result, { requested: 'abc', ran: 'abc', runId: '1', window: 'w', suite: 'full' }), /^## Staging acceptance - ACCEPTED$/m)
})

test('a null figure is refused, not read as zero', () => {
  const input = good()
  const rows = input.rows.map((r) => (r.name === 'period.revenue' && r.source === 'sql' ? { ...r, value: null } : r))
  const result = verifyEvidence({ ...input, numbersText: rows.map((r) => JSON.stringify(r)).join('\n') })
  assert.equal(result.verdict, 'NOT PROVEN')
  says(result.reasons, 'period.revenue/sql: null')
})

test('a missing source is refused and named', () => {
  const input = good()
  const rows = input.rows.filter((r) => !(r.name === 'period.discounts' && r.source === 'sql'))
  const result = verifyEvidence({ ...input, numbersText: rows.map((r) => JSON.stringify(r)).join('\n') })
  assert.equal(result.verdict, 'NOT PROVEN')
  says(result.reasons, 'missing: period.discounts/sql')
})

test('a source nobody declared is refused', () => {
  const input = good()
  const rows = [...input.rows, { name: 'period.revenue', source: 'screen', value: 100, kind: 'core' }]
  const result = verifyEvidence({ ...input, numbersText: rows.map((r) => JSON.stringify(r)).join('\n') })
  assert.equal(result.verdict, 'NOT PROVEN')
  says(result.reasons, 'unknown source "screen"')
})

test('a figure nobody declared is refused', () => {
  const input = good()
  const rows = [...input.rows, { name: 'period.magic', source: 'api', value: 1, kind: 'extra' }]
  const result = verifyEvidence({ ...input, numbersText: rows.map((r) => JSON.stringify(r)).join('\n') })
  assert.equal(result.verdict, 'NOT PROVEN')
  says(result.reasons, 'a figure nobody declared')
})

test('the same figure twice from the same source is refused', () => {
  const input = good()
  const rows = [...input.rows, { name: 'period.revenue', source: 'api', value: 100, kind: 'core' }]
  const result = verifyEvidence({ ...input, numbersText: rows.map((r) => JSON.stringify(r)).join('\n') })
  assert.equal(result.verdict, 'NOT PROVEN')
  says(result.reasons, 'recorded twice')
})

test('a value that is not whole piasters is refused', () => {
  const input = good()
  const rows = input.rows.map((r) => (r.name === 'period.revenue' && r.source === 'api' ? { ...r, value: 100.005 } : r))
  const result = verifyEvidence({ ...input, numbersText: rows.map((r) => JSON.stringify(r)).join('\n') })
  assert.equal(result.verdict, 'NOT PROVEN')
  says(result.reasons, 'not a finite whole number of piasters')
})

test('sources that disagree on a core figure are FAILED, not accepted', () => {
  const input = good()
  const rows = input.rows.map((r) => (r.name === 'period.expenses' && r.source === 'sql' ? { ...r, value: 101 } : r))
  const result = verifyEvidence({ ...input, numbersText: rows.map((r) => JSON.stringify(r)).join('\n') })
  assert.equal(result.verdict, 'FAILED')
  says(result.reasons, 'period.expenses: the sources disagree')
})

test('a corrupt figures line is refused with its line number', () => {
  const input = good()
  const result = verifyEvidence({ ...input, numbersText: input.numbersText + '{not json\n' })
  assert.equal(result.verdict, 'NOT PROVEN')
  says(result.reasons, 'not JSON')
})

test('a corrupt results file is refused, and the report is still written', () => {
  const input = good()
  const result = verifyEvidence({ ...input, resultsText: '{"suites": [' })
  assert.equal(result.verdict, 'NOT PROVEN')
  says(result.reasons, 'the results file is not JSON')
  const report = renderReport(result, { requested: 'abc', ran: 'abc', runId: '1', window: 'w', suite: 'full' })
  assert.match(report, /^## Staging acceptance - NOT PROVEN$/m)
  assert.doesNotMatch(report, /ACCEPTED/)
})

test('a required step that did not run blocks acceptance', () => {
  const input = good()
  const specs = REQUIRED_TESTS.filter((r) => r.id !== 'close-shift').map((r) => ({ title: r.match, status: 'passed' as const }))
  const result = verifyEvidence({ ...input, resultsText: results(specs) })
  assert.equal(result.verdict, 'NOT PROVEN')
  says(result.reasons, 'required step "close-shift" did not run')
})

test('a required step that was skipped blocks acceptance', () => {
  const input = good()
  const specs = REQUIRED_TESTS.map((r) => ({ title: r.match, status: (r.id === 'salary' ? 'skipped' : 'passed') as 'passed' | 'skipped' }))
  const result = verifyEvidence({ ...input, resultsText: results(specs) })
  assert.equal(result.verdict, 'NOT PROVEN')
  says(result.reasons, 'required step "salary" was skipped')
})

test('a quick run can never be accepted, and says why', () => {
  const input = good()
  const specs = REQUIRED_TESTS.filter((r) => !r.slow).map((r) => ({ title: r.match, status: 'passed' as const }))
  const result = verifyEvidence({ ...input, resultsText: results(specs), suite: 'quick' })
  assert.equal(result.verdict, 'NOT PROVEN')
  says(result.reasons, 'the quick suite leaves out the @slow steps')
})

test('a staging job that did not succeed blocks acceptance', () => {
  const input = good()
  const result = verifyEvidence({ ...input, stagingResult: 'failure' })
  assert.equal(result.verdict, 'NOT PROVEN')
  says(result.reasons, 'the staging job ended failure')
})

test('a missing figures file is refused instead of compared as empty', () => {
  const input = good()
  const result = verifyEvidence({ ...input, numbersText: null })
  assert.equal(result.verdict, 'NOT PROVEN')
  says(result.reasons, 'the figures file is missing')
})

test('a figure read two ways is explained, and changes no verdict', () => {
  // The owner's decision of 16 Dec 2026, later than the rule this test used to assert: two definitions of the period's
  // expenses are both real, so their difference is an explanation line - not a failure and not a pass.
  const input = good()
  const rows = input.rows.map((r) => (r.name === 'period.expenses.profit' && r.source === 'ui' ? { ...r, value: 10 } : r))
  const result = verifyEvidence({ ...input, numbersText: rows.map((r) => JSON.stringify(r)).join('\n') })
  assert.equal(result.verdict, 'ACCEPTED')
  assert.ok(result.explanations.some((e) => e.includes('period.expenses.profit')), JSON.stringify(result.explanations))
  assert.match(renderReport(result, { requested: 'abc', ran: 'abc', runId: '1', window: 'w', suite: 'full' }), /Explained, not judged/)
})

test('the two definitions of the period expenses are explained with both numbers, and never compared as one', () => {
  const input = good()
  const rows = input.rows.map((r) => (r.name === 'period.expenses.profit' ? { ...r, value: 40 } : r))
  const result = verifyEvidence({ ...input, numbersText: rows.map((r) => JSON.stringify(r)).join('\n') })
  assert.equal(result.verdict, 'ACCEPTED')
  const line = result.explanations.find((e) => e.includes('two definitions'))
  assert.ok(line, JSON.stringify(result.explanations))
  assert.match(line!, /the expense ledger says 100/)
  assert.match(line!, /cash ledger says 40/)
  // And the ledger figure itself is still proven from all three sources: the explanation does not touch it.
  assert.equal(result.reasons.length, 0)
})

test('a run labelled quick is refused even when every required step is present', () => {
  // Belt and braces: a quick run's results file is missing the slow steps anyway, but a mislabelled run must not slip
  // through the label alone.
  const input = good()
  const result = verifyEvidence({ ...input, suite: 'quick' })
  assert.equal(result.verdict, 'NOT PROVEN')
  says(result.reasons, 'not the full day')
})
