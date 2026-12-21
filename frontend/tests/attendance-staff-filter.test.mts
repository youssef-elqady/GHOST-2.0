import assert from 'node:assert/strict'
import test from 'node:test'
import { staffFilterFromSearch } from '../lib/attendance-filter.ts'

// Suppression 2 of 7, components/admin-attendance.tsx:141 (21 Dec 2026). The workers page links to the attendance page per
// person (/admin/attendance?staff=<userId>), and the page reads that one value from the address bar on arrival. The server
// render has no address bar, so the read cannot happen during render without the two renders disagreeing.

test('the page opens filtered on the person the link names', () => {
  assert.equal(staffFilterFromSearch('?staff=9f2c1b7e'), '9f2c1b7e')
  assert.equal(staffFilterFromSearch('?day=2026-12-21&staff=9f2c1b7e'), '9f2c1b7e')
})

test('no staff in the address means everyone, which is the page with no filter at all', () => {
  assert.equal(staffFilterFromSearch(''), null)
  assert.equal(staffFilterFromSearch('?day=2026-12-21&kind=login'), null)
  assert.equal(staffFilterFromSearch('?staff='), null)
})

test('the other filters in the address are never mistaken for the staff filter', () => {
  assert.equal(staffFilterFromSearch('?staffUser=9f2c1b7e'), null)
  assert.equal(staffFilterFromSearch('?day=staff'), null)
})
