import test from 'node:test'
import assert from 'node:assert/strict'
import { posShortcut } from '../lib/pos-shortcuts.ts'

test('F2, F9 and Escape map to search, confirm and clear', () => {
  assert.equal(posShortcut({ key: 'F2' }, false), 'search')
  assert.equal(posShortcut({ key: 'F9' }, false), 'confirm')
  assert.equal(posShortcut({ key: 'Escape' }, false), 'clear')
})
test('barcode scanner input is never captured', () => {
  for (const key of ['1', '0', 'a', 'Enter', 'Tab', ' ']) assert.equal(posShortcut({ key }, false), null)
})
test('an open modal dialog owns every key', () => {
  for (const key of ['F2', 'F9', 'Escape']) assert.equal(posShortcut({ key }, true), null)
})
test('modified, repeated or already handled keys are ignored', () => {
  assert.equal(posShortcut({ key: 'F9', ctrlKey: true }, false), null)
  assert.equal(posShortcut({ key: 'F2', shiftKey: true }, false), null)
  assert.equal(posShortcut({ key: 'F9', repeat: true }, false), null)
  assert.equal(posShortcut({ key: 'Escape', defaultPrevented: true }, false), null)
})
