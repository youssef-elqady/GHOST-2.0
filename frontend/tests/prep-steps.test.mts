import { test } from 'node:test'
import assert from 'node:assert/strict'
import { prepCard, prepSteps } from '../lib/prep-steps.ts'

test('a run-on preparation line becomes numbered steps, one action each', () => {
  const text = 'نسكافيه ٣ جم (معلقة ونصف) يذوب في ٥٠ مل مياه سخنة + لبن ١٥٠ مل + تلج ١٠ جم، سكر حسب الرغبة، يخلط ويصب في كوب بالاستيك.'
  const steps = prepSteps(text)
  assert.ok(steps.length >= 4, `expected several steps, got ${steps.length}: ${JSON.stringify(steps)}`)
  assert.ok(steps[0].includes('نسكافيه'))
  assert.ok(steps.some((s) => s.includes('لبن ١٥٠ مل')))
  assert.ok(steps.some((s) => s.includes('سكر حسب الرغبة')))
  assert.ok(steps.every((s) => s.length > 0))
})

test('a text the owner already numbered keeps his own steps', () => {
  const steps = prepSteps('١) حط التلج\n٢) صب اللبن\n٣) قلّب وقدّم')
  assert.deepEqual(steps, ['حط التلج', 'صب اللبن', 'قلّب وقدّم'])
})

test('an empty card has no steps', () => {
  assert.deepEqual(prepSteps(null), [])
  assert.deepEqual(prepSteps('   '), [])
})

test('the preparation guide shape: only the numbered steps are returned', () => {
  const text = 'المقادير لكوب واحد:\n- 150 مل لبن سائل\n- 5 جم نسكافيه\n\nالخطوات:\n1. ضع الماء في كوب صغير.\n2. أضف النسكافيه.\n3. أضف السكر.\n4. قلّب جيدًا حتى يذوب.'
  assert.deepEqual(prepSteps(text), ['ضع الماء في كوب صغير.', 'أضف النسكافيه.', 'أضف السكر.', 'قلّب جيدًا حتى يذوب.'])
})

// The card the bar reads has three parts, and each one must survive the trip from the stored text to the screen
// (owner, 4 Dec 2026): المقادير scannable, التقديم quiet, الخطوات in order.
test('a stored prep text becomes ingredients, serving kit and ordered steps', () => {
  const text = [
    'المقادير لكوب واحد:',
    '- 5 جم نسكافيه',
    '- 50 مل مياه ساخنة',
    '- 150 مل لبن سائل',
    '- 120 جم ثلج',
    'التقديم: كوب بلاستيك بارد، غطاء كوب، شاليمو، منديل',
    '',
    'الخطوات:',
    '1. حط 5 جم نسكافيه والسكر في كوب صغير.',
    '2. ضيف 50 مل مياه سخنة وقلّب.',
    '3. حط 120 جم تلج في الكوب.',
  ].join('\n')

  const card = prepCard(text)

  assert.deepEqual(card.ingredients, [
    { qty: '5 جم', name: 'نسكافيه' },
    { qty: '50 مل', name: 'مياه ساخنة' },
    { qty: '150 مل', name: 'لبن سائل' },
    { qty: '120 جم', name: 'ثلج' },
  ])
  assert.deepEqual(card.serving, ['كوب بلاستيك بارد', 'غطاء كوب', 'شاليمو', 'منديل'])
  assert.equal(card.steps.length, 3)
  assert.equal(card.steps[0], 'حط 5 جم نسكافيه والسكر في كوب صغير.')
  assert.ok(!card.steps.some((s) => s.startsWith('1.')))
})

test('a bottled drink has steps but no ingredient list', () => {
  const card = prepCard('العبوة: بتتقدم جاهزة ومبردة كما هي من المورد.\n\nالخطوات:\n1. هات بيبسي من التلاجة.\n2. افتحها وقدمها.')
  assert.deepEqual(card.ingredients, [])
  assert.equal(card.steps.length, 2)
})

test('an empty card is empty, not a broken line', () => {
  assert.deepEqual(prepCard(null), { ingredients: [], serving: [], steps: [] })
  assert.deepEqual(prepCard('   '), { ingredients: [], serving: [], steps: [] })
})
