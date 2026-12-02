'use client'

import { createContext, useCallback, useContext, useEffect, useMemo, useRef, useState, type ReactNode } from 'react'
import { clearDeviceQueryCache } from '@/lib/device-query'
import { clearRefreshUncertainty, RefreshUnavailableError, configureApiAuth, logoutRequest, refreshAccessToken, type AuthResponse } from '@/lib/ghost-api'

export type AdminUser = { id: string; username: string; fullName: string; roles: string[]; welcomeName?: string | null }
type AuthValue = { token: string | null; restoring: boolean; user: AdminUser | null; setSession: (token: string, user: AdminUser, expiresAtUtc: string) => void; clearSession: () => void; logout: () => Promise<void> }
const AuthContext = createContext<AuthValue | null>(null)

export function AdminAuthProvider({ children }: { children: ReactNode }) {
  const [connectionError, setConnectionError] = useState<RefreshUnavailableError | null>(null)
  const [retryKey, setRetryKey] = useState(0)
  const epoch = useRef(0)
  const [token, setToken] = useState<string | null>(null)
  const [user, setUser] = useState<AdminUser | null>(null)
  const [expiresAt, setExpiresAt] = useState<string | null>(null)
  useEffect(() => {
    const expireSession = () => { epoch.current++; setConnectionError(null); configureApiAuth({ token: null }); clearDeviceQueryCache(); setToken(null); setUser(null); setExpiresAt(null) }
    const unavailable = (event: Event) => setConnectionError((event as CustomEvent<RefreshUnavailableError>).detail)
    window.addEventListener('ghost-auth-unavailable', unavailable)
    window.addEventListener('ghost-admin-session-expired', expireSession)
    return () => { window.removeEventListener('ghost-auth-unavailable', unavailable); window.removeEventListener('ghost-admin-session-expired', expireSession) }
  }, [])
  const [restoring, setRestoring] = useState(true)
  const applyAuth = useCallback((auth: AuthResponse) => {
    setConnectionError(null)
    configureApiAuth({ token: auth.accessToken })
    setToken(auth.accessToken); setUser(auth.user); setExpiresAt(auth.expiresAtUtc)
  }, [])
  useEffect(() => { configureApiAuth({ token, onRefreshed: applyAuth }) }, [token, applyAuth])
  // A failed read-only probe is retried; an ambiguous rotating POST is not.
  useEffect(() => {
    let cancelled = false
    const generation = epoch.current
    const apply = () => !cancelled && generation === epoch.current
    refreshAccessToken().then((auth) => {
      if (!apply()) return
      if (auth) applyAuth(auth)
      else { configureApiAuth({ token: null }); setToken(null); setUser(null); setExpiresAt(null); setConnectionError(null) }
    }).catch((e: unknown) => { if (apply()) setConnectionError(e instanceof RefreshUnavailableError ? e : new RefreshUnavailableError()) })
      .finally(() => { if (apply()) setRestoring(false) })
    return () => { cancelled = true }
  }, [applyAuth, retryKey])
  useEffect(() => {
    if (!connectionError || connectionError.ambiguous) return
    const timer = window.setTimeout(() => setRetryKey((k) => k + 1), 15000)
    return () => window.clearTimeout(timer)
  }, [connectionError])
  useEffect(() => {
    if (!token || !expiresAt || connectionError) return
    const remaining = new Date(expiresAt).getTime() - Date.now()
    if (!Number.isFinite(remaining)) return
    const generation = epoch.current
    const timeout = window.setTimeout(async () => {
      try {
        const auth = await refreshAccessToken()
        if (generation !== epoch.current) return
        if (auth) applyAuth(auth)
        else window.dispatchEvent(new Event('ghost-admin-session-expired'))
      } catch (e) { if (generation === epoch.current) setConnectionError(e instanceof RefreshUnavailableError ? e : new RefreshUnavailableError()) }
    }, Math.max(remaining - 60_000, 0))
    return () => window.clearTimeout(timeout)
  }, [token, expiresAt, applyAuth, connectionError])
  const setSession = useCallback((nextToken: string, nextUser: AdminUser, nextExpiresAt: string) => { epoch.current++; clearRefreshUncertainty(); setConnectionError(null); clearDeviceQueryCache(); setToken(nextToken); setUser(nextUser); setExpiresAt(nextExpiresAt) }, [])
  const clearSession = useCallback(() => { epoch.current++; clearRefreshUncertainty(); setConnectionError(null); clearDeviceQueryCache(); configureApiAuth({ token: null }); setToken(null); setUser(null); setExpiresAt(null) }, [])
  const logout = useCallback(async () => { await logoutRequest(); clearSession() }, [clearSession])
  const value = useMemo(() => ({ token, restoring, user, setSession, clearSession, logout }), [token, restoring, user, setSession, clearSession, logout])
  const notice = connectionError && <div className="auth-reconnect" role="status"><p>{connectionError.message}</p>{!connectionError.ambiguous && <button type="button" onClick={() => setRetryKey((k) => k + 1)}>إعادة المحاولة</button>}{connectionError.ambiguous && <button type="button" onClick={() => { void logout() }}>تسجيل الدخول مجددًا</button>}</div>
  return <AuthContext.Provider value={value}>{notice}{!token && connectionError ? null : children}</AuthContext.Provider>
}

export function useAdminAuth() {
  const value = useContext(AuthContext)
  if (!value) throw new Error('useAdminAuth must be used inside AdminAuthProvider.')
  return value
}
