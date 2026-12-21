import { test } from 'node:test'
import assert from 'node:assert/strict'
import { readFileSync } from 'node:fs'
import { fileURLToPath } from 'node:url'
import path from 'node:path'

// The printed slip is the only thing a customer takes away (owner, 4 Dec 2026). The theme work scoped the invoice-row print
// rules to .invoice-sheet so admin screens stop inheriting them when printed; these tests keep the slip itself covered.

const here = path.dirname(fileURLToPath(import.meta.url))
const css = readFileSync(path.join(here, '..', 'app', 'globals.css'), 'utf8')
const sheet = readFileSync(path.join(here, '..', 'components', 'invoice-sheet.tsx'), 'utf8')
// The row markup lives in the shared slip pieces, which the real invoice and the test slip both render.
const parts = readFileSync(path.join(here, '..', 'components', 'receipt-parts.tsx'), 'utf8')

test('the printed slip keeps the row rules', () => {
  assert.match(sheet, /print-only invoice-sheet/)
  assert.match(parts, /invoice-row strong/)
  for (const rule of ['.invoice-sheet .invoice-row{', '.invoice-sheet .invoice-row span{', '.invoice-sheet .invoice-row b{', '.invoice-sheet .invoice-row.strong{', '.invoice-sheet .invoice-row.strong b']) {
    assert.ok(css.includes(rule), `missing print rule: ${rule}`)
  }
})

test('no bare invoice-row rule is left in the print block', () => {
  // A rule like `.invoice-row{...}` inside @media print would style every admin screen's rows when the page is printed.
  const printBodies: string[] = []
  let at = css.indexOf('@media print')
  while (at !== -1) {
    let depth = 0
    let i = css.indexOf('{', at)
    const start = i
    for (; i < css.length; i++) {
      if (css[i] === '{') depth++
      else if (css[i] === '}') { depth--; if (depth === 0) break }
    }
    printBodies.push(css.slice(start, i))
    at = css.indexOf('@media print', i)
  }
  assert.ok(printBodies.length > 0, 'no @media print block found')
  for (const body of printBodies) {
    const bare = body.match(/(^|[};\n])\s*\.invoice-row[.a-z-]*\s*\{/g) ?? []
    assert.deepEqual(bare, [], `unscoped print rule: ${bare.join(', ')}`)
  }
})
