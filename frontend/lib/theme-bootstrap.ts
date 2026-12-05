/**
 * Decides the theme while the head is parsed, before the first paint. Light is the default (owner, 5 Dec 2026), so the
 * server HTML carries no theme class on <html>, and this script only adds class="dark" when the user saved exactly "dark".
 * It is a plain inline script: next/script beforeInteractive is queued for the app's JS bundle, so on a slow PC the page
 * painted in the wrong theme first.
 */
export const THEME_STORAGE_KEY = 'ghost-theme'

export const THEME_BOOTSTRAP = `(function(){var d=document.documentElement;try{var s=window.localStorage.getItem('${THEME_STORAGE_KEY}');d.classList.toggle('dark',s==='dark')}catch(_){}})();`
