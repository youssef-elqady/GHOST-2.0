import test from 'node:test'
import assert from 'node:assert/strict'
import { toCsv } from '../lib/csv.ts'

test('csv has a BOM, quotes commas and quotes, and neutralises formulas', () => {
  const out = toCsv(['a', 'b'], [['x,y', 'say "hi"'], ['=SUM(A1)', 3], [null, -5]])
  assert.equal(out.charCodeAt(0), 0xFEFF)
  assert.match(out, /"x,y","say ""hi"""/)
  assert.match(out, /'=SUM\(A1\)/)
  assert.match(out, /\r\n,-5$/)
})
