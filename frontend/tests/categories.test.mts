import test from 'node:test'
import assert from 'node:assert/strict'
import { SECTIONS, sectionOf, groupProducts } from '../lib/categories.ts'

test('there are ten POS tiles in the owner order', () => {
  assert.deepEqual(SECTIONS.map((s) => s.label), ['فريش', 'سموزي', 'موهيتو', 'ميلك شيك', 'مشروبات باردة', 'مشروبات ساخنة', 'مشروبات جاهزة', 'حلويات', 'سناكس', 'إضافات'])
})

test('every category name used by menu v3 lands on the intended tile', () => {
  const cases: [string, string, string][] = [
    ['عصائر فريش', 'مانجو فريش', 'fresh'], ['سموزي', 'سموزي مانجو', 'smoothie'], ['موهيتو', 'بلو لاجون', 'mojito'],
    ['ميلك شيك', 'اوريو', 'shake'], ['مشروبات باردة', 'ايس كوفي', 'cold'], ['شاي وقهوة', 'شاي', 'hot'], ['مشروبات ساخنة أخرى', 'يانسون', 'hot'],
    ['مشروبات غازية', 'Pepsi', 'ready'], ['مياه', 'مياه معدنية', 'ready'], ['مشروبات الطاقة', 'Monster', 'ready'], ['عصائر معلبة', 'Juhayna', 'ready'],
    ['حلويات وشوكولاتة', 'طاجن نوتيلا', 'sweets'], ['سناكس أخرى', 'اندومي', 'snacks'], ['بسكويت', 'أوريو', 'snacks'], ['شيبسي', 'شيبسي', 'snacks'], ['إضافات', 'اضافة نوتيلا', 'extras'],
  ]
  for (const [cat, name, want] of cases) assert.equal(sectionOf(cat, name), want, `${cat} / ${name}`)
})

test('legacy and unknown categories still resolve without rewriting data', () => {
  assert.equal(sectionOf('مشروبات باردة تُعمل في المكان', 'ايس كوفي'), 'cold')
  assert.equal(sectionOf('مشروبات باردة تُعمل في المكان', 'سموزي فراولة'), 'smoothie')
  assert.equal(sectionOf('مشروبات باردة تُعمل في المكان', 'فراولة موهيتو'), 'mojito')
  assert.equal(sectionOf('', 'اضافة صوص'), 'extras')
  assert.equal(sectionOf('xyz', 'qwe'), 'other')
})

test('groupProducts: "none" shows nothing, a tile shows only its products', () => {
  const ps = [{ name: 'شاي', category: 'شاي وقهوة' }, { name: 'Pepsi', category: 'مشروبات غازية' }]
  assert.equal(groupProducts(ps, 'none').length, 0)
  assert.deepEqual(groupProducts(ps, 'hot').map((g) => g.id), ['hot'])
  assert.equal(groupProducts(ps, 'all').length, 2)
})
