import assert from 'node:assert/strict'
import test from 'node:test'
import { EXPENSE_SOURCES, NO_EXPENSE_SOURCE, expenseSourceLabel, expenseSourceProblem } from '../lib/expense-sources.ts'

// Owner, 16 Dec 2026: no preselected payment source - the admin chooses explicitly before saving - and the treasury is
// not a source for an expense. The old screen arrived with «من برة» already picked, so an expense nobody chose a source
// for was recorded as paid from the admin's own pocket and the venue booked a debt it did not owe.
test('an expense is never preselected a source, and saving without one is refused', () => {
  assert.equal(NO_EXPENSE_SOURCE, '')
  assert.equal(expenseSourceProblem(NO_EXPENSE_SOURCE), 'اختر مصدر الدفع: من درج الشيفت، أو من مالك الشخصي.')
})

test('the picker offers the drawer and the admin pocket, and never the treasury', () => {
  assert.deepEqual(EXPENSE_SOURCES.map((o) => o.value), ['Drawer', 'Outside'])
  assert.ok(!EXPENSE_SOURCES.some((o) => o.value === 'Treasury'))
  assert.equal(expenseSourceProblem('Treasury'), 'المصروف مش بيتدفع من الخزنة. اختار درج الشيفت أو مالك الشخصي.')
})

test('the admin pocket reads as his own words, and the two allowed sources save', () => {
  assert.equal(EXPENSE_SOURCES[1].label, 'دفعه الأدمن من ماله الشخصي — يُسجل مستحقًا له')
  assert.equal(expenseSourceProblem('Drawer'), null)
  assert.equal(expenseSourceProblem('Outside'), null)
})

test('a saved row names where the money came from, and an old treasury row keeps its own name', () => {
  assert.equal(expenseSourceLabel('Drawer'), 'من الدرج')
  assert.equal(expenseSourceLabel('Outside'), 'من ماله الشخصي')
  assert.equal(expenseSourceLabel('Treasury'), 'من الخزنة (قبل القاعدة)')
})
