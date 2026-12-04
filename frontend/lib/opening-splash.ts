// Static opening screen. The words never change day to day and nothing here reads a database, an API or the internet.
export const SPLASH_BASMALA = 'بسم الله الرحمن الرحيم'
// At-Talaq 2 and 3, as two lines inside the ornate brackets, the ۝ marking the end of the first ayah.
export const SPLASH_VERSE_LINE1 = '﴿وَمَن يَتَّقِ اللَّهَ يَجْعَل لَّهُ مَخْرَجًا'
export const SPLASH_AYAH_END = '۝'
export const SPLASH_VERSE_LINE2 = 'وَيَرْزُقْهُ مِنْ حَيْثُ لَا يَحْتَسِبُ﴾'
export const SPLASH_VERSE_SOURCE = 'سورة الطلاق – الآيتان ٢ و٣'
// The owner's exact dua, split at his comma only so it sets on two lines.
export const SPLASH_DUA_LEAD = 'اللهم بارك لنا في رزقنا،'
export const SPLASH_DUA_REST = 'واجعل عملنا رزقًا حلالًا طيبًا مباركًا فيه'
export const SPLASH_BRAND = 'GHOST • PLAYSTATION & CAFÉ'
export const SPLASH_SHOW_MS = 3000
// Optional recitation: basmala, then the two phrases of the verse on screen (At-Talaq 2, last phrase; At-Talaq 3, first phrase). About 15.2 s.
// With sound, the splash closes when it ends; SPLASH_AUDIO_CEILING_MS is the hard stop. Without sound it closes at SPLASH_SHOW_MS.
export const SPLASH_AUDIO_SRC = '/brand/opening-recitation.mp3'
export const SPLASH_AUDIO_VOLUME = 0.5
export const SPLASH_AUDIO_CEILING_MS = 18000
export const SPLASH_SEEN_KEY = 'ghost-opening-splash-seen'

/** Once per window launch, never under automated browser tests, and never if storage cannot be read. */
export function shouldShowSplash(seen: string | null, automated: boolean): boolean {
  return seen === null && !automated
}

// Two windows opened together (staff and admin) must not both recite. One claims the sound; the other shows the screen silently.
// In the desktop shell the claim is made in its main process, because the two windows keep separate storage there.
export const SPLASH_AUDIO_CLAIM_KEY = 'ghost-opening-audio-claim'
export const SPLASH_AUDIO_CLAIM_MS = 20000

/** True if this caller may play. `last` is the time of the previous claim, if any. */
export function canClaimAudio(last: number | null, now: number): boolean {
  return last === null || !Number.isFinite(last) || now < last || now - last >= SPLASH_AUDIO_CLAIM_MS
}

export function claimAudioFromStorage(storage: Pick<Storage, 'getItem' | 'setItem'>, now: number): boolean {
  const raw = storage.getItem(SPLASH_AUDIO_CLAIM_KEY)
  const last = raw === null || raw === '' ? null : Number(raw)
  if (!canClaimAudio(last, now)) return false
  storage.setItem(SPLASH_AUDIO_CLAIM_KEY, String(now))
  return true
}
