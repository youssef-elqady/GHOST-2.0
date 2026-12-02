import test from 'node:test'
import assert from 'node:assert/strict'
import { DEFAULT_CATEGORIES, tileKeyOf } from '../lib/tiles.ts'

const cats = [...DEFAULT_CATEGORIES, { id: 'c-custom', name: 'وجبات خفيفة', iconKey: 'pizza', sortOrder: 11, isHidden: false, builtInKey: null }]

test('default categories are the ten built-in tiles', () => {
  assert.equal(DEFAULT_CATEGORIES.length, 10)
  assert.ok(DEFAULT_CATEGORIES.every((c) => c.builtInKey === c.id && c.iconKey.length > 0))
})
test('exact category name wins, ignoring spacing and Arabic letter variants', () => {
  assert.equal(tileKeyOf(cats, 'وجبات  خفيفه', 'x'), 'c-custom')
  assert.equal(tileKeyOf(cats, 'مشروبات ساخنة', 'x'), 'hot')
})
test('legacy names still land on the built-in tile', () => {
  assert.equal(tileKeyOf(cats, 'شاي وقهوة', 'شاي'), 'hot')
  assert.equal(tileKeyOf(cats, 'بسكويت', 'أوريو'), 'snacks')
})
test('a renamed built-in tile keeps its products by the new name', () => {
  const renamed = cats.map((c) => (c.id === 'hot' ? { ...c, name: 'ساخن' } : c))
  assert.equal(tileKeyOf(renamed, 'ساخن', 'شاي'), 'hot')
  assert.equal(tileKeyOf(renamed, 'شاي وقهوة', 'شاي'), 'hot')
})
test('unknown category falls to other', () => { assert.equal(tileKeyOf(cats, 'xyz', 'qwe'), 'other') })
