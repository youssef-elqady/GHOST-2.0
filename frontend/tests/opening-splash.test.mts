import assert from 'node:assert/strict'
import test from 'node:test'
import vm from 'node:vm'
import {
  SPLASH_BASMALA, SPLASH_DUA_LEAD, SPLASH_DUA_REST, SPLASH_AUDIO_CEILING_MS, SPLASH_AUDIO_CLAIM_MS, claimAudioFromStorage, SPLASH_AYAH_END, SPLASH_SHOW_MS, SPLASH_VERSE_LINE1, SPLASH_VERSE_LINE2, SPLASH_VERSE_SOURCE, shouldShowSplash, SPLASH_BOOTSTRAP, SPLASH_SEEN_KEY, hasAudioOutput,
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

// The head script is what paints the splash from the first frame, so run the real string against fake browser globals.
function runBootstrap(opts: { webdriver: boolean; seen: string | null; storageThrows?: boolean }) {
  const attrs = new Map<string, string>()
  const store = new Map<string, string>()
  if (opts.seen !== null) store.set(SPLASH_SEEN_KEY, opts.seen)
  const sandbox = {
    navigator: { webdriver: opts.webdriver },
    window: { sessionStorage: { getItem: (k: string) => { if (opts.storageThrows) throw new Error('blocked'); return store.get(k) ?? null }, setItem: (k: string, v: string) => void store.set(k, v) } },
    document: { documentElement: { setAttribute: (k: string, v: string) => void attrs.set(k, v) } },
  }
  vm.runInNewContext(SPLASH_BOOTSTRAP, sandbox)
  return { shown: attrs.get('data-splash') === 'on', seenAfter: store.get(SPLASH_SEEN_KEY) ?? null }
}

test('the head script shows the splash once per launch, never under automation, never when storage fails', () => {
  assert.deepEqual(runBootstrap({ webdriver: false, seen: null }), { shown: true, seenAfter: '1' })
  assert.deepEqual(runBootstrap({ webdriver: false, seen: '1' }), { shown: false, seenAfter: '1' })
  assert.deepEqual(runBootstrap({ webdriver: true, seen: null }), { shown: false, seenAfter: null })
  assert.equal(runBootstrap({ webdriver: false, seen: null, storageThrows: true }).shown, false)
  // it must agree with the rule the rest of the code uses
  for (const [seen, automated] of [[null, false], ['1', false], [null, true]] as const) {
    assert.equal(runBootstrap({ webdriver: automated, seen }).shown, shouldShowSplash(seen, automated))
  }
})

test('sound is only attempted when there is an output device', () => {
  assert.equal(hasAudioOutput([{ kind: 'audioinput' }, { kind: 'videoinput' }]), false)
  assert.equal(hasAudioOutput([]), false)
  assert.equal(hasAudioOutput([{ kind: 'audiooutput' }]), true)
  assert.equal(hasAudioOutput(null), true)
  assert.equal(hasAudioOutput(undefined), true)
})
