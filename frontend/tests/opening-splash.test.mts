import assert from 'node:assert/strict'
import test from 'node:test'
import {
  SPLASH_BASMALA, SPLASH_DUA_LEAD, SPLASH_DUA_REST, SPLASH_AUDIO_CEILING_MS, SPLASH_AUDIO_CLAIM_MS, claimAudioFromStorage, SPLASH_AYAH_END, SPLASH_SHOW_MS, SPLASH_VERSE_LINE1, SPLASH_VERSE_LINE2, SPLASH_VERSE_SOURCE, shouldShowSplash,
} from '../lib/opening-splash.ts'

test('the splash carries the owner\'s exact words', () => {
  assert.equal(SPLASH_BASMALA, 'بسم الله الرحمن الرحيم')
  assert.equal(`${SPLASH_VERSE_LINE1} ${SPLASH_AYAH_END} ${SPLASH_VERSE_LINE2}`, '﴿وَمَن يَتَّقِ اللَّهَ يَجْعَل لَّهُ مَخْرَجًا ۝ وَيَرْزُقْهُ مِنْ حَيْثُ لَا يَحْتَسِبُ﴾')
  assert.equal(SPLASH_VERSE_SOURCE, 'سورة الطلاق – الآيتان ٢ و٣')
  assert.equal(`${SPLASH_DUA_LEAD} ${SPLASH_DUA_REST}`, 'اللهم بارك لنا في رزقنا، واجعل عملنا رزقًا حلالًا طيبًا مباركًا فيه')
})

test('it shows once per window launch, never under automation, and stays short', () => {
  assert.equal(shouldShowSplash(null, false), true)
  assert.equal(shouldShowSplash('1', false), false)
  assert.equal(shouldShowSplash(null, true), false)
  assert.ok(SPLASH_AUDIO_CEILING_MS > 15.3 * 1000 + 1000)
  assert.ok(SPLASH_SHOW_MS >= 2000 && SPLASH_SHOW_MS <= 4000)
})

test('only the first of two windows opened together may play the recitation', () => {
  const store = new Map<string, string>()
  const storage = { getItem: (k: string) => store.get(k) ?? null, setItem: (k: string, v: string) => void store.set(k, v) }
  assert.equal(claimAudioFromStorage(storage, 1_000_000), true)
  assert.equal(claimAudioFromStorage(storage, 1_000_000 + 500), false)
  assert.equal(claimAudioFromStorage(storage, 1_000_000 + SPLASH_AUDIO_CLAIM_MS - 1), false)
  assert.equal(claimAudioFromStorage(storage, 1_000_000 + SPLASH_AUDIO_CLAIM_MS), true) // a later launch plays again
  store.set('ghost-opening-audio-claim', 'garbage')
  assert.equal(claimAudioFromStorage(storage, 5), true) // an unreadable claim never mutes forever
})
