import test from 'node:test'
import assert from 'node:assert/strict'
import { readdirSync, readFileSync, statSync, existsSync } from 'node:fs'
import { join } from 'node:path'
import { translateServerMessage } from '../lib/server-messages.ts'

const walk = (d: string): string[] =>
  readdirSync(d).flatMap((f) => {
    const p = join(d, f)
    if (/\/(bin|obj|Migrations)$/.test(p)) return []
    return statSync(p).isDirectory() ? walk(p) : p.endsWith('.cs') ? [p] : []
  })

/** English messages the backend can return to a person (Result failures and rule exceptions). Interpolated parts become X. */
function backendMessages(): string[] {
  const found = new Set<string>()
  const call = /(?:Failure|BusinessRuleValidationException|InvalidOperationException)\(\s*((?:\$?"(?:[^"\\]|\\.)*"\s*\+?\s*)+)/g
  for (const f of walk('../backend/src')) {
    const src = readFileSync(f, 'utf8')
    for (const m of src.matchAll(call)) {
      const text = [...m[1].matchAll(/\$?"((?:[^"\\]|\\.)*)"/g)].map((x) => x[1]).join('').replace(/\{[^}]*\}/g, 'X')
      if (/[A-Za-z]{4}/.test(text) && !/[\u0600-\u06ff]/.test(text)) found.add(text)
    }
  }
  return [...found].sort()
}

test('every backend message has an Arabic rule, or is on the known list that shrinks over time', () => {
  const baselinePath = 'tests/server-messages-untranslated.txt'
  const baseline = new Set(existsSync(baselinePath) ? readFileSync(baselinePath, 'utf8').split('\n').filter(Boolean) : [])
  const all = backendMessages()
  assert.ok(all.length > 100, 'scan found the backend messages')
  const untranslated = all.filter((m) => translateServerMessage(m) === null)
  const fresh = untranslated.filter((m) => !baseline.has(m))
  assert.deepEqual(fresh, [], 'a new English message needs a rule in lib/server-messages.ts')
})
