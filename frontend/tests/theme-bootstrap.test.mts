import assert from 'node:assert/strict'
import test from 'node:test'
import vm from 'node:vm'
import { THEME_BOOTSTRAP, THEME_STORAGE_KEY } from '../lib/theme-bootstrap.ts'

// Runs the real head script against a fake <html>. The server HTML carries no theme class (light is the default, owner 5 Dec 2026), so an empty set is the start state.
function run(saved: string | null, throws = false) {
  const classes = new Set<string>()
  const sandbox = {
    window: { localStorage: { getItem: (k: string) => { if (throws) throw new Error('blocked'); return k === THEME_STORAGE_KEY ? saved : null } } },
    document: { documentElement: { classList: {
      toggle: (c: string, on: boolean) => { if (on) classes.add(c); else classes.delete(c) },
      add: (c: string) => void classes.add(c),
    } } },
  }
  vm.runInNewContext(THEME_BOOTSTRAP, sandbox)
  return classes.has('dark')
}

test('the first paint is light unless the user saved dark (owner, 5 Dec 2026)', () => {
  assert.equal(run(null), false)
  assert.equal(run('light'), false)
  assert.equal(run('garbage'), false)
  assert.equal(run(null, true), false) // storage blocked: still light
  assert.equal(run('dark'), true)
})
