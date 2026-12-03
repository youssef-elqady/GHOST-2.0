import { test } from 'node:test'
import assert from 'node:assert/strict'
import { prepSteps } from '../lib/prep-steps.ts'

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
