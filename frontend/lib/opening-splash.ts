// Static opening screen. The words never change day to day and nothing here reads a database, an API or the internet.
export const SPLASH_BASMALA = 'بسم الله الرحمن الرحيم'
export const SPLASH_VERSE = '﴿وَقُل رَّبِّ زِدْنِي عِلْمًا﴾'
export const SPLASH_VERSE_SOURCE = 'سورة طه – 114'
// The owner's exact dua, split at his comma only so it sets on two lines.
export const SPLASH_DUA_LEAD = 'اللهم بارك لنا في رزقنا،'
export const SPLASH_DUA_REST = 'واجعل عملنا رزقًا حلالًا طيبًا مباركًا فيه'
export const SPLASH_BRAND = 'GHOST • PLAYSTATION & CAFÉ'
export const SPLASH_SHOW_MS = 3000
export const SPLASH_SEEN_KEY = 'ghost-opening-splash-seen'

/** Once per window launch, never under automated browser tests, and never if storage cannot be read. */
export function shouldShowSplash(seen: string | null, automated: boolean): boolean {
  return seen === null && !automated
}
