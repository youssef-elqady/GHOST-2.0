/**
 * Reads the evidence a staging run left behind, decides, writes the report and exits with the decision.
 *
 * Run by the report job. Nothing here touches the network, a database or a browser: it is a reader of files with a
 * verdict, which is why the same rules can be tested without any of that.
 */
import { readFileSync, writeFileSync, mkdirSync } from 'node:fs'
import { dirname } from 'node:path'
import { renderReport, verifyEvidence } from './evidence.mts'

const arg = (name: string, fallback = ''): string => {
  const index = process.argv.indexOf(`--${name}`)
  return index >= 0 && process.argv[index + 1] !== undefined ? process.argv[index + 1] : fallback
}

const read = (path: string): string | null => {
  if (path === '') return null
  try {
    return readFileSync(path, 'utf8')
  } catch {
    return null
  }
}

const numbersPath = arg('numbers')
const resultsPath = arg('results')
const meta = {
  requested: arg('requested'),
  ran: arg('ran'),
  runId: arg('run-id'),
  window: arg('window'),
  suite: arg('suite'),
}

const result = verifyEvidence({
  numbersText: read(numbersPath),
  resultsText: read(resultsPath),
  stagingResult: arg('staging-result', 'unknown'),
  suite: meta.suite,
})

const markdown = renderReport(result, meta)
const out = arg('out')
if (out !== '') {
  mkdirSync(dirname(out), { recursive: true })
  writeFileSync(out, markdown)
}
const jsonPath = arg('json')
if (jsonPath !== '') {
  mkdirSync(dirname(jsonPath), { recursive: true })
  writeFileSync(jsonPath, JSON.stringify({ verdict: result.verdict, reasons: result.reasons, counts: result.counts, rows: result.rows }, null, 2))
}

console.log(markdown)
console.log(`verdict=${result.verdict} figures=${result.rows.length} tests=${result.counts.total}`)
for (const reason of result.reasons) console.log(`reason: ${reason}`)
process.exit(result.verdict === 'ACCEPTED' ? 0 : 1)
