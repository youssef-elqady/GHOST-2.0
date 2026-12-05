import assert from 'node:assert/strict'
import test from 'node:test'
import vm from 'node:vm'
import { THEME_BOOTSTRAP, THEME_STORAGE_KEY } from '../lib/theme-bootstrap.ts'

// Runs the real head script against a fake <html>. The server HTML starts with class "dark", so `dark` is the start state.
function run(saved: string | null, throws = false) {
  const classes = new Set<string>(['dark'])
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

test('the first paint is dark unless the user saved light', () => {
  assert.equal(run(null), true)
  assert.equal(run('dark'), true)
  assert.equal(run('light'), false)
  assert.equal(run('garbage'), true)
  assert.equal(run(null, true), true) // storage blocked: still dark
})
