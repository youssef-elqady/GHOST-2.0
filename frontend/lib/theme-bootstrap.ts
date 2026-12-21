/**
 * Decides the theme while the head is parsed, before the first paint. Light is the default (owner, 5 Dec 2026), so the
 * server HTML carries no theme class on <html>, and this script only adds class="dark" when the user saved exactly "dark".
 * It is a plain inline script: next/script beforeInteractive is queued for the app's JS bundle, so on a slow PC the page
 * painted in the wrong theme first.
 */
export const THEME_STORAGE_KEY = 'ghost-theme'

export const THEME_BOOTSTRAP = `(function(){var d=document.documentElement;try{var s=window.localStorage.getItem('${THEME_STORAGE_KEY}');d.classList.toggle('dark',s==='dark')}catch(_){}})();`

/**
 * The theme the page was actually painted in, read back off <html> after the first client render
 * (components/theme-provider.tsx:28-37, suppression 1 of 7, 21 Dec 2026). The class is the only source: the head script
 * above put it there before the first paint, so the provider's context starts on the theme the screen is already showing.
 */
export function paintedTheme(hasDarkClass: boolean): 'light' | 'dark' {
  return hasDarkClass ? 'dark' : 'light'
}
