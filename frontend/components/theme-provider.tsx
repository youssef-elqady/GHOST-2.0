'use client'

import {
  createContext,
  useCallback,
  useContext,
  useEffect,
  useMemo,
  useState,
  useSyncExternalStore,
  type ReactNode,
} from 'react'

import { paintedTheme } from '@/lib/theme-bootstrap'

export type GhostTheme = 'light' | 'dark'

type ThemeContextValue = {
  theme: GhostTheme
  isDark: boolean
  setTheme: (theme: GhostTheme) => void
  toggleTheme: () => void
}

const ThemeContext = createContext<ThemeContextValue | null>(null)

/** The server HTML carries no theme class, so light is what the server render is told (owner, 5 Dec 2026). */
const serverTheme = (): GhostTheme => 'light'

/** The theme the page is painted in: the class the head script applied before the first paint. */
const readPaintedTheme = (): GhostTheme => paintedTheme(document.documentElement.classList.contains('dark'))

/** The class on <html> is the only thing that changes the painted theme, so it is the only thing worth watching. */
function subscribeToPaintedTheme(onChange: () => void) {
  const observer = new MutationObserver(onChange)
  observer.observe(document.documentElement, { attributes: true, attributeFilter: ['class'] })
  return () => observer.disconnect()
}

export function ThemeProvider({ children }: { children: ReactNode }) {
  // The theme is a value that lives outside React, so it is read with the hook built for that: the server snapshot is
  // light, and the client snapshot is the class the head script already applied. The context is therefore right on the
  // hydration render instead of one paint later, which is what kept a light flash on a dark page (owner, 21 Dec 2026).
  const painted = useSyncExternalStore(subscribeToPaintedTheme, readPaintedTheme, serverTheme)
  // A theme the person chose in this session, which outranks the painted one until the page reloads.
  const [chosen, setChosen] = useState<GhostTheme | null>(null)
  const theme = chosen ?? painted

  useEffect(() => {
    document.documentElement.classList.toggle('dark', theme === 'dark')

    try {
      window.localStorage.setItem('ghost-theme', theme)
    } catch {
      // Theme still works for this session when browser storage is unavailable.
    }
  }, [theme])

  const setTheme = useCallback((nextTheme: GhostTheme) => {
    setChosen(nextTheme)
  }, [])

  const toggleTheme = useCallback(() => {
    setChosen((current) => (current ?? painted) === 'dark' ? 'light' : 'dark')
  }, [painted])

  const value = useMemo<ThemeContextValue>(() => ({
    theme,
    isDark: theme === 'dark',
    setTheme,
    toggleTheme,
  }), [theme, setTheme, toggleTheme])

  return <ThemeContext.Provider value={value}>{children}</ThemeContext.Provider>
}

export function useTheme() {
  const context = useContext(ThemeContext)

  if (!context) {
    throw new Error('useTheme must be used within GHOST ThemeProvider.')
  }

  return context
}
