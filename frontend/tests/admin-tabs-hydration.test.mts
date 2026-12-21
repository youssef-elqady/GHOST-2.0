import assert from 'node:assert/strict'
import test from 'node:test'
import { MAX_TABS, nextTabs, parseStoredTabs } from '../lib/admin-tabs-state.ts'

// Suppression 3 of 7, components/admin-tabs.tsx:80 (21 Dec 2026). The strip lives in sessionStorage, which the server
// render cannot read, so the tabs are restored in an effect after the first client render. What is restored is whatever
// this tab wrote earlier, so nothing in it is trusted. These cases pin the restore, and the navigation rule it feeds.

const stored = (...hrefs: string[]) => JSON.stringify(hrefs.map((href) => ({ href, label: href })))

test('the strip comes back exactly as it was left', () => {
  const tabs = parseStoredTabs(stored('/admin/sales', '/admin/products'))
  assert.deepEqual(tabs.map((t) => t.href), ['/admin/sales', '/admin/products'])
})

test('nothing stored, or nothing readable, restores an empty strip instead of failing the page', () => {
  assert.deepEqual(parseStoredTabs(null), [])
  assert.deepEqual(parseStoredTabs(''), [])
  assert.deepEqual(parseStoredTabs('not json'), [])
  assert.deepEqual(parseStoredTabs('{}'), [])
  assert.deepEqual(parseStoredTabs('"a string"'), [])
})

test('an entry that is not an admin page is dropped, and the rest of the strip survives', () => {
  const raw = JSON.stringify([
    { href: '/admin/sales', label: 'المبيعات' },
    { href: '/staff/pos', label: 'الكاشير' },
    { href: '/admin/products' },
    { label: 'بلا مسار' },
    null,
    'admin',
    { href: '/admin/devices', label: 'الأجهزة' },
  ])
  assert.deepEqual(parseStoredTabs(raw).map((t) => t.href), ['/admin/sales', '/admin/devices'])
})

test('the strip never restores more tabs than it is allowed to hold', () => {
  const many = Array.from({ length: MAX_TABS + 5 }, (_, i) => `/admin/p${i}`)
  const tabs = parseStoredTabs(stored(...many))
  assert.equal(tabs.length, MAX_TABS)
  assert.equal(tabs[0].href, '/admin/p0')
})

test('a restored strip is what the next navigation rewrites, not a new one beside it', () => {
  const restored = parseStoredTabs(stored('/admin/sales', '/admin/products'))
  const next = nextTabs({ stored: restored, current: '/admin/devices', label: 'الأجهزة', opened: false, active: '/admin/sales' })
  assert.deepEqual(next.map((t) => t.href), ['/admin/devices', '/admin/products'])
})
