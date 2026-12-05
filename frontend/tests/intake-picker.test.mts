import assert from 'node:assert/strict'
import test from 'node:test'
import {
  INTAKE_MATCH_LIMIT, intakeEffectiveTab, intakeMatches, intakeTabCounts, intakeTabRows, nextIntakeOption, normalizeIntakeSearch, otherIntakeTab,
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
  assert.equal(normalizeIntakeSearch('مؤقت'), normalizeIntakeSearch('موقت'))
  assert.equal(normalizeIntakeSearch('مائدة'), normalizeIntakeSearch('مايده'))
  assert.deepEqual(intakeMatches([p('8', 'مؤسسة', true), p('9', 'شائع', true)], 'موسس').map((x) => x.id), ['8'])
  assert.deepEqual(intakeMatches([p('9', 'شائع', true)], 'شايع').map((x) => x.id), ['9'])
  assert.deepEqual(intakeMatches([p('7', 'شاى', true)], 'شاي').map((x) => x.id), ['7'])
})

test('a typed search stops at the match limit, an empty one does not', () => {
  const many = Array.from({ length: 150 }, (_, i) => p(String(i), `منتج ${i}`, i % 2 === 0))
  assert.equal(intakeMatches(many, 'منتج').length, INTAKE_MATCH_LIMIT)
  assert.equal(intakeMatches(many, '').length, 150)
})

test('each tab holds only its own group and both show their size', () => {
  const all = intakeMatches(products, '')
  assert.deepEqual(intakeTabCounts(all), { ingredients: 3, ready: 3 })
  assert.deepEqual(intakeTabRows(all, 'ingredients').map((x) => x.id), ['1', '2', '3'])
  assert.deepEqual(intakeTabRows(all, 'ready').map((x) => x.id), ['4', '5', '6'])
  assert.deepEqual(intakeTabCounts(intakeMatches(products, 'سكر')), { ingredients: 1, ready: 0 })
  assert.deepEqual(intakeTabCounts([]), { ingredients: 0, ready: 0 })
  assert.deepEqual(intakeTabRows([], 'ready'), [])
  // a product with no isIngredient flag is a ready-made item
  assert.deepEqual(intakeTabRows([{ id: 'x', name: 'x' }], 'ready').map((x) => x.id), ['x'])
})

test('typing jumps to the tab that has the match, never to an empty list', () => {
  assert.equal(intakeEffectiveTab('ingredients', { ingredients: 2, ready: 1 }), 'ingredients')
  assert.equal(intakeEffectiveTab('ingredients', { ingredients: 0, ready: 1 }), 'ready')
  assert.equal(intakeEffectiveTab('ready', { ingredients: 4, ready: 0 }), 'ingredients')
  assert.equal(intakeEffectiveTab('ready', { ingredients: 0, ready: 0 }), 'ready')
  assert.equal(otherIntakeTab('ingredients'), 'ready')
  assert.equal(otherIntakeTab('ready'), 'ingredients')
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
