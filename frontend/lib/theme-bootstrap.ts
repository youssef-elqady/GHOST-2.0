/**
 * Decides the theme while the head is parsed, before the first paint. Dark is the default (the venue runs dark), so the
 * server HTML already carries class="dark" on <html>, and this script only takes it off when the user saved "light".
 * It is a plain inline script: next/script beforeInteractive is queued for the app's JS bundle, so on a slow PC the page
 * painted in the wrong theme first.
 */
export const THEME_STORAGE_KEY = 'ghost-theme'

export const THEME_BOOTSTRAP = `(function(){var d=document.documentElement;try{var s=window.localStorage.getItem('${THEME_STORAGE_KEY}');d.classList.toggle('dark',s!=='light')}catch(_){d.classList.add('dark')}})();`
