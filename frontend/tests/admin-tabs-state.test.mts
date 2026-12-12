import assert from 'node:assert/strict'
import test from 'node:test'
import { MAX_TABS, nextTabs, tabAfterClose, type AdminTab } from '../lib/admin-tabs-state.ts'

// Owner, 12 Dec 2026: a page opens in the tab he is on, and a new tab appears only when he presses + and picks the page
// himself. These are the strip's own rules, tested without a browser.
const tabs = (...hrefs: string[]): AdminTab[] => hrefs.map((href) => ({ href, label: href }))
const hrefs = (list: AdminTab[]) => list.map((t) => t.href)

test('a plain navigation replaces the tab he was on and keeps its place', () => {
  const next = nextTabs({ stored: tabs('/admin/sales', '/admin/products'), current: '/admin/devices', label: 'الأجهزة', opened: false, active: '/admin/sales' })
  assert.deepEqual(hrefs(next), ['/admin/devices', '/admin/products'])
  assert.equal(next[0].label, 'الأجهزة')
})

test('the strip does not grow from plain navigation, however many pages he visits', () => {
  let strip = tabs('/admin')
  for (const page of ['/admin/sales', '/admin/devices', '/admin/products']) {
    strip = nextTabs({ stored: strip, current: page, label: page, opened: false, active: strip[strip.length - 1].href })
  }
  assert.equal(strip.length, 1)
  assert.deepEqual(hrefs(strip), ['/admin/products'])
})

test('the + menu is the one thing that adds a tab', () => {
  const next = nextTabs({ stored: tabs('/admin/sales'), current: '/admin/products', label: 'المنتجات', opened: true, active: '/admin/sales' })
  assert.deepEqual(hrefs(next), ['/admin/sales', '/admin/products'])
})

test('a page already open in another tab is switched to, not opened twice', () => {
  const next = nextTabs({ stored: tabs('/admin/sales', '/admin/products'), current: '/admin/sales', label: 'المبيعات', opened: true, active: '/admin/products' })
  assert.deepEqual(hrefs(next), ['/admin/sales', '/admin/products'])
})

test('the strip stops at ten tabs and drops the oldest', () => {
  const full = tabs(...Array.from({ length: MAX_TABS }, (_, i) => `/admin/p${i}`))
  const next = nextTabs({ stored: full, current: '/admin/new', label: 'جديد', opened: true, active: '/admin/p9' })
  assert.equal(next.length, MAX_TABS)
  assert.equal(next[0].href, '/admin/p1')
  assert.equal(next[next.length - 1].href, '/admin/new')
})

test('the first page of a session is the only tab, with no active tab to replace', () => {
  const next = nextTabs({ stored: [], current: '/admin/sales', label: 'المبيعات', opened: false, active: null })
  assert.deepEqual(hrefs(next), ['/admin/sales'])
})

test('with no remembered active tab the last one makes way, so the strip still never grows', () => {
  const next = nextTabs({ stored: tabs('/admin/sales', '/admin/products'), current: '/admin/devices', label: 'الأجهزة', opened: false, active: null })
  assert.deepEqual(hrefs(next), ['/admin/sales', '/admin/devices'])
})

test('closing a tab falls back to the last one left, and to the admin home when none is left', () => {
  assert.deepEqual(tabAfterClose(tabs('/admin/sales', '/admin/products'), '/admin/sales'), { tabs: tabs('/admin/products'), fallback: '/admin/products' })
  assert.deepEqual(tabAfterClose(tabs('/admin/sales'), '/admin/sales'), { tabs: [], fallback: null })
})

test('closing a tab that is not the active one leaves the rest in order', () => {
  const { tabs: left } = tabAfterClose(tabs('/admin/sales', '/admin/products', '/admin/devices'), '/admin/products')
  assert.deepEqual(hrefs(left), ['/admin/sales', '/admin/devices'])
})
