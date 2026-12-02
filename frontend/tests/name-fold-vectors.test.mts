import { test } from 'node:test'
import assert from 'node:assert/strict'
import { readFileSync } from 'node:fs'
import { foldName } from '../lib/customer-search.ts'

// Runs docs/v2/golden-vectors.json (fold + foldInvalid) against the real frontend foldName.
const vectors = JSON.parse(readFileSync(new URL('../../docs/v2/golden-vectors.json', import.meta.url), 'utf8'))

for (const [i, v] of (vectors.fold as { in: string; out: string }[]).entries()) {
  test(`fold vector ${i}: ${JSON.stringify(v.in)}`, () => {
    assert.equal(foldName(v.in), v.out)
    assert.equal(foldName(v.out), v.out)
  })
}
for (const [i, s] of (vectors.foldInvalid as string[]).entries()) {
  test(`foldInvalid vector ${i}: ${JSON.stringify(s)}`, () => {
    assert.equal(foldName(s), '')
  })
}
