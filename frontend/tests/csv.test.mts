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
