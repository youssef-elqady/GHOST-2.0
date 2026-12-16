import { test } from 'node:test'
import assert from 'node:assert/strict'
import { fullSalaryBody, fullSalaryHandover, salaryLeft, salaryMonthFor, suggestedMonthly, PAY_MONTH_DAYS } from '../lib/worker-pay.ts'

// The owner's case: salary 9,000, advances 1,200, earned 282, nothing else paid.
test('a full salary with 1,200 already advanced hands over 7,800 and leaves nothing against him', () => {
  const result = fullSalaryHandover({ monthlyAmount: 9000, paid: 0, advances: 1200 })
  assert.equal(result.handover, 7800) // what leaves the treasury
  assert.equal(result.after, 0)       // what the salary ledger records against him
})

test('nothing paid and nothing advanced hands over the whole salary and closes the month', () => {
  assert.deepEqual(fullSalaryHandover({ monthlyAmount: 9000, paid: 0, advances: 0 }), { handover: 9000, after: 0 })
})

test('a part already paid is not paid twice', () => {
  assert.deepEqual(fullSalaryHandover({ monthlyAmount: 9000, paid: 3000, advances: 0 }), { handover: 6000, after: 0 })
})

test('advances above what is left hand over nothing and leave the excess against him', () => {
  const result = fullSalaryHandover({ monthlyAmount: 9000, paid: 500, advances: 9000 })
  assert.equal(result.handover, 0)
  assert.equal(result.after, -500)
})

test('the two figures always add up to the month: paid + handover + advances − after = salary', () => {
  for (const input of [
    { monthlyAmount: 9000, paid: 0, advances: 1200 },
    { monthlyAmount: 7000, paid: 2500, advances: 300 },
    { monthlyAmount: 4500, paid: 4500, advances: 0 },
  ]) {
    const { handover, after } = fullSalaryHandover(input)
    const total = Math.round((input.paid + handover + input.advances - after) * 100) / 100
    assert.equal(total, input.monthlyAmount)
  }
})

// الباقي من المرتب (owner, 11 Dec 2026): the salary the admin wrote minus what was withdrawn and what was already paid,
// shown beside المستحق. It is never the same number as المستحق unless the month was worked in full.
test('the salary left is the salary minus what was withdrawn and paid', () => {
  assert.equal(salaryLeft({ monthlyAmount: 1000, paid: 0, advances: 500 }), 500)
})

test('a new salary recomputes against the same withdrawals', () => {
  assert.equal(salaryLeft({ monthlyAmount: 2000, paid: 0, advances: 500 }), 1500)
})

test('a month worked short of full shows a salary left above the attendance due', () => {
  // 1,000 salary, 20 of 30 shifts worked, 500 withdrawn: due 666.67, salary left 500.
  const due = Math.round((1000 * 20) / 30 * 100) / 100
  assert.equal(due, 666.67)
  assert.equal(salaryLeft({ monthlyAmount: 1000, paid: 0, advances: 500 }), 500)
})

test('paying more than the salary leaves it negative instead of hiding it', () => {
  assert.equal(salaryLeft({ monthlyAmount: 1000, paid: 800, advances: 500 }), -300)
})

test('a fully paid month leaves nothing', () => {
  assert.equal(salaryLeft({ monthlyAmount: 1000, paid: 500, advances: 500 }), 0)
})

test('the handover never goes below zero, so the negative stays a display', () => {
  assert.equal(fullSalaryHandover({ monthlyAmount: 1000, paid: 800, advances: 500 }).handover, 0)
  assert.equal(salaryLeft({ monthlyAmount: 1000, paid: 800, advances: 500 }), -300)
})

// Owner, 12 Dec 2026: the day rate is only a calculator - 200 a day means a 6,000 month - and it multiplies by 30 days,
// never by the days that happened to be worked.
test('a day rate suggests a month of 30 days, whatever was attended', () => {
  assert.equal(PAY_MONTH_DAYS, 30)
  assert.equal(suggestedMonthly(200), 6000)
  assert.equal(suggestedMonthly(70), 2100)
  assert.equal(suggestedMonthly(0), 0)
})

// The month paid in full is a computed zero, not a locked period: the pay button disappears and the number reads zero.
test('a month paid in full leaves nothing to hand over', () => {
  assert.deepEqual(fullSalaryHandover({ monthlyAmount: 3000, paid: 3000, advances: 0 }), { handover: 0, after: 0 })
  assert.equal(salaryLeft({ monthlyAmount: 3000, paid: 3000, advances: 0 }), 0)
})

// Paying past the approved amount is allowed after the warning, and it shows as a negative remainder rather than hiding.
test('paying past the approved amount reads negative instead of being clamped away', () => {
  assert.equal(salaryLeft({ monthlyAmount: 3000, paid: 3500, advances: 0 }), -500)
})

// Owner, 16 Dec 2026: the salary month travels with the payment. The full-salary button on the November page pays in
// December, so a body built from the paid instant settles December and leaves November payable - it must carry the month
// the page is showing.
test('the full-salary body carries the month the page is showing, not the month it is paid in', () => {
  const body = fullSalaryBody({ month: '2026-11', amount: 3000, staffUserId: 'staff-1', paidAt: '2026-12-01T00:30:00.000Z' })
  assert.equal(body.salaryMonth, '2026-11')
  assert.equal(body.category, 'مرتبات')
  assert.equal(body.amount, 3000)
  assert.equal(body.paidAt, '2026-12-01T00:30:00.000Z')   // the real instant the money left stays real
  assert.equal(body.note, 'مرتب 2026-11')
})

// The expenses screen names the month for a salary only: an advance and every other heading are counted by the month
// they were paid in, which is what the ledger does.
test('only a salary on the expenses screen names a salary month', () => {
  assert.equal(salaryMonthFor('مرتبات', '2026-12-16'), '2026-12')
  assert.equal(salaryMonthFor(' مرتبات ', '2026-11-30'), '2026-11')
  assert.equal(salaryMonthFor('سلف', '2026-12-16'), null)
  assert.equal(salaryMonthFor('إيجار', '2026-12-16'), null)
  assert.equal(salaryMonthFor('مرتبات', ''), null)          // not a calendar day: the server derives it instead
  assert.equal(salaryMonthFor('مرتبات', '16/12/2026'), null)
})
