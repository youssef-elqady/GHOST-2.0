import test from 'node:test'
import assert from 'node:assert/strict'
import { toCsv } from '../lib/csv.ts'
import { sumMoney, toMoney2 } from '../lib/money-sum.ts'

test('csv has a BOM, quotes commas and quotes, and neutralises formulas', () => {
  const out = toCsv(['a', 'b'], [['x,y', 'say "hi"'], ['=SUM(A1)', 3], [null, -5]])
  assert.equal(out.charCodeAt(0), 0xFEFF)
  assert.match(out, /"x,y","say ""hi"""/)
  assert.match(out, /'=SUM\(A1\)/)
  assert.match(out, /\r\n,-5$/)
})

test('money cells export with exactly two decimals (sumMoney + toMoney2)', () => {
  const total = sumMoney([10.1, 20.2, 30.3])
  const out = toCsv(['الصنف', 'الإجمالي'], [['شاي', toMoney2(60)], ['بيبسي', toMoney2(total)], ['قهوة', toMoney2(12.75)]])
  assert.match(out, /60\.00/)
  assert.match(out, /60\.60/)
  assert.match(out, /12\.75/)
  // The raw float sum would have serialized as 60.599999999999994.
  assert.doesNotMatch(out, /60\.6(?!\d)/)
})

// The reports, employees and profit exports: same rule, and the non-money cells (counts, hours,
// margins) keep their plain value so a percentage does not get a currency's two decimals.
test('report-shaped export writes money at two decimals and leaves counts alone', () => {
  const out = toCsv(['القسم', 'البند', 'القيمة'], [
    ['ملخص', 'عدد الفواتير', 12],
    ['ملخص', 'إجمالي الإيراد', toMoney2(1995)],
    ['ملخص', 'ساعات اللعب', 41.75],
    ['ملخص', 'صافي الإيراد', toMoney2(sumMoney([10.1, 20.2, 30.3]))],
  ])
  assert.match(out, /عدد الفواتير,12/)
  assert.match(out, /إجمالي الإيراد,1995\.00/)
  assert.match(out, /ساعات اللعب,41\.75/)
  assert.match(out, /صافي الإيراد,60\.60/)
})

// Negative money is a number, not text: the formula guard used to apostrophe-prefix "-1400.00", and Excel then
// skipped it in every SUM (the owner's profit export understated cost by exactly the losses).
test('a negative money cell stays a number the spreadsheet can sum', () => {
  const out = toCsv(['البند', 'القيمة'], [['مرتجعات', toMoney2(-1400)], ['تكلفة', toMoney2(-0.5)], ['صافي', toMoney2(200)]])
  assert.match(out, /مرتجعات,-1400\.00/)
  assert.match(out, /تكلفة,-0\.50/)
  assert.doesNotMatch(out, /'-/)
  const cells = out.split('\r\n')[1].split(',')
  assert.equal(Number(cells[1]), -1400)
  // A real formula is still neutralised, so the guard still does its job.
  const guarded = toCsv(['a'], [['-1+1'], ['=SUM(A1)'], ['@cmd']])
  assert.match(guarded, /'-1\+1/)
  assert.match(guarded, /'=SUM\(A1\)/)
  assert.match(guarded, /'@cmd/)
})
