import assert from 'node:assert/strict'
import test from 'node:test'
import {
  SPLASH_BASMALA, SPLASH_DUA_LEAD, SPLASH_DUA_REST, SPLASH_SHOW_MS, SPLASH_VERSE, SPLASH_VERSE_SOURCE, shouldShowSplash,
} from '../lib/opening-splash.ts'

test('the splash carries the owner\'s exact words', () => {
  assert.equal(SPLASH_BASMALA, 'بسم الله الرحمن الرحيم')
  assert.equal(SPLASH_VERSE, '﴿وَقُل رَّبِّ زِدْنِي عِلْمًا﴾')
  assert.equal(SPLASH_VERSE_SOURCE, 'سورة طه – 114')
  assert.equal(`${SPLASH_DUA_LEAD} ${SPLASH_DUA_REST}`, 'اللهم بارك لنا في رزقنا، واجعل عملنا رزقًا حلالًا طيبًا مباركًا فيه')
})

test('it shows once per window launch, never under automation, and stays short', () => {
  assert.equal(shouldShowSplash(null, false), true)
  assert.equal(shouldShowSplash('1', false), false)
  assert.equal(shouldShowSplash(null, true), false)
  assert.ok(SPLASH_SHOW_MS >= 2000 && SPLASH_SHOW_MS <= 4000)
})
