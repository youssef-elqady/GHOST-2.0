import test from 'node:test'
import assert from 'node:assert/strict'
import { pageCount } from '../lib/pagination.ts'

test('a list that leaves its total out does not print NaN', () => {
  const pages = pageCount(undefined, undefined, 0)
  assert.equal(Number.isNaN(pages), false)
  assert.equal(pages, 1)
})

test('an empty page of a known size is one page, not zero', () => {
  assert.equal(pageCount(0, 25, 0), 1)
})

test('a real total divides by the page size and rounds up', () => {
  assert.equal(pageCount(26, 25, 25), 2)
  assert.equal(pageCount(25, 25, 25), 1)
})

test('a page size the response forgot falls back to the rows on screen', () => {
  assert.equal(pageCount(undefined, undefined, 7), 1)
  assert.equal(pageCount(30, 0, 7), 5)
})
