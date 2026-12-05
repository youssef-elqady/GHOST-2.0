import assert from 'node:assert/strict'
import test from 'node:test'
import {
  INTAKE_MATCH_LIMIT, intakeFlat, intakeGroups, intakeMatches, nextIntakeOption, normalizeIntakeSearch,
} from '../lib/intake-picker.ts'

const p = (id: string, name: string, isIngredient: boolean) => ({ id, name, isIngredient })

const products = [
  p('1', 'سكر', true),
  p('2', 'شاي العروسة', true),
  p('3', 'نسكافيه', true),
  p('4', 'شيبسي', false),
  p('5', 'بيبسي', false),
  p('6', 'مياه معدنية', false),
]

test('the list opens whole before anything is typed', () => {
  // The owner's 5 Dec complaint: an empty box that showed nothing read as "there is no list".
  assert.deepEqual(intakeMatches(products, '').map((x) => x.id), ['1', '2', '3', '4', '5', '6'])
  assert.deepEqual(intakeMatches(products, '   ').map((x) => x.id), ['1', '2', '3', '4', '5', '6'])
})

test('typing narrows by name, Arabic-safe', () => {
  assert.deepEqual(intakeMatches(products, 'شاي').map((x) => x.id), ['2'])
  // ى/ي and ة/ه and hamza forms must not hide a product from the owner's spelling.
  assert.equal(normalizeIntakeSearch('شاى'), normalizeIntakeSearch('شاي'))
  assert.equal(normalizeIntakeSearch('مياه'), normalizeIntakeSearch('مياة'))
  assert.equal(normalizeIntakeSearch('أرز'), normalizeIntakeSearch('ارز'))
  assert.equal(normalizeIntakeSearch('سُكَّر'), normalizeIntakeSearch('سكر'))
  assert.deepEqual(intakeMatches([p('7', 'شاى', true)], 'شاي').map((x) => x.id), ['7'])
})

test('a typed search stops at the match limit, an empty one does not', () => {
  const many = Array.from({ length: 30 }, (_, i) => p(String(i), `منتج ${i}`, i % 2 === 0))
  assert.equal(intakeMatches(many, 'منتج').length, INTAKE_MATCH_LIMIT)
  assert.equal(intakeMatches(many, '').length, 30)
})

test('خامات comes before منتجات جاهزة and an empty group disappears', () => {
  const groups = intakeGroups(intakeMatches(products, ''))
  assert.deepEqual(groups.map((g) => g.label), ['خامات', 'منتجات جاهزة'])
  assert.deepEqual(groups[0].rows.map((x) => x.id), ['1', '2', '3'])
  assert.deepEqual(groups[1].rows.map((x) => x.id), ['4', '5', '6'])
  assert.deepEqual(intakeGroups(intakeMatches(products, 'سكر')).map((g) => g.label), ['خامات'])
  assert.deepEqual(intakeGroups(intakeMatches(products, 'شيبسي')).map((g) => g.label), ['منتجات جاهزة'])
  assert.deepEqual(intakeGroups([]), [])
})

test('the flat list the arrow keys walk is the grouped list in reading order', () => {
  const groups = intakeGroups(intakeMatches(products, ''))
  assert.deepEqual(intakeFlat(groups).map((x) => x.id), ['1', '2', '3', '4', '5', '6'])
  assert.deepEqual(intakeFlat([]), [])
})

test('arrow keys stay inside the list', () => {
  assert.equal(nextIntakeOption(-1, 6, 'ArrowDown'), 0)
  assert.equal(nextIntakeOption(0, 6, 'ArrowDown'), 1)
  assert.equal(nextIntakeOption(5, 6, 'ArrowDown'), 5)
  assert.equal(nextIntakeOption(1, 6, 'ArrowUp'), 0)
  assert.equal(nextIntakeOption(0, 6, 'ArrowUp'), 0)
  assert.equal(nextIntakeOption(-1, 6, 'ArrowUp'), 0)
  assert.equal(nextIntakeOption(0, 0, 'ArrowDown'), -1)
  assert.equal(nextIntakeOption(-1, 0, 'ArrowUp'), -1)
})

test('a group title is never left as the last visible line', async () => {
  const { strandedHeaderFix } = await import('../lib/intake-picker.ts')
  // header 0-20, rows 20-60, 60-100, header 100-120, row 120-160
  const slots = [
    { top: 0, bottom: 20, header: true }, { top: 20, bottom: 60, header: false }, { top: 60, bottom: 100, header: false },
    { top: 100, bottom: 120, header: true }, { top: 120, bottom: 160, header: false },
  ]
  assert.equal(strandedHeaderFix(slots, 0, 123, 200), 100) // header visible, its row only 3px in
  assert.equal(strandedHeaderFix(slots, 0, 110, 200), 100) // header half visible, no row
  assert.equal(strandedHeaderFix(slots, 0, 100, 60), null) // header not visible yet
  assert.equal(strandedHeaderFix(slots, 0, 140, 20), null) // a row is visible under it
  assert.equal(strandedHeaderFix(slots, 0, 129, 200), 100) // 9px of a 40px row is a sliver, not a row
  assert.equal(strandedHeaderFix(slots, 40, 100, 60), null)
  assert.equal(strandedHeaderFix(slots, 0, 110, 10), 10) // never scrolls past the end of the box
})
