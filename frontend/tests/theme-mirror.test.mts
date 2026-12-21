import assert from 'node:assert/strict'
import test from 'node:test'
import vm from 'node:vm'
import { THEME_BOOTSTRAP, THEME_STORAGE_KEY, paintedTheme } from '../lib/theme-bootstrap.ts'

// Suppression 1 of 7, components/theme-provider.tsx:34 (21 Dec 2026). After the first client render the provider copies the
// theme the page was already painted in into React state, so the toggle starts from the value on screen instead of from
// the light default. What it copies is the class the head script put on <html>, and nothing else.

function painted(saved: string | null, storageThrows = false) {
  const classes = new Set<string>()
  vm.runInNewContext(THEME_BOOTSTRAP, {
    window: {
      localStorage: {
        getItem: (key: string) => {
          if (storageThrows) throw new Error('blocked')
          return key === THEME_STORAGE_KEY ? saved : null
        },
      },
    },
    document: {
      documentElement: {
        classList: {
          toggle: (name: string, on: boolean) => { if (on) classes.add(name); else classes.delete(name) },
          add: (name: string) => void classes.add(name),
        },
      },
    },
  })
  return paintedTheme(classes.has('dark'))
}

test('the provider reads back the theme the page is painted in', () => {
  assert.equal(paintedTheme(true), 'dark')
  assert.equal(paintedTheme(false), 'light')
})

test('a page painted dark starts the toggle on dark, not on the light default', () => {
  assert.equal(painted('dark'), 'dark')
})

test('a page painted light stays light, including when nothing was saved or storage is blocked', () => {
  assert.equal(painted(null), 'light')
  assert.equal(painted('light'), 'light')
  assert.equal(painted('garbage'), 'light')
  assert.equal(painted(null, true), 'light')
})
