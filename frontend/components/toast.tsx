'use client'

import { createContext, useCallback, useContext, useEffect, useMemo, useRef, useState, type ReactNode } from 'react'

type Toast = { id: number; text: string }
const ToastContext = createContext<{ success: (text: string) => void } | null>(null)

const VISIBLE_MS = 6000

/** Non-blocking success notices. Only call after a request has actually succeeded. No actions (no Undo): nothing here can reverse a server change. */
export function ToastProvider({ children }: { children: ReactNode }) {
  const [toasts, setToasts] = useState<Toast[]>([])
  const nextId = useRef(1)
  const timers = useRef(new Map<number, ReturnType<typeof setTimeout>>())
  const dismiss = useCallback((id: number) => {
    const t = timers.current.get(id)
    if (t) clearTimeout(t)
    timers.current.delete(id)
    setToasts((list) => list.filter((x) => x.id !== id))
  }, [])
  const success = useCallback((text: string) => {
    const id = nextId.current++
    setToasts((list) => [...list.slice(-2), { id, text }])
    timers.current.set(id, setTimeout(() => dismiss(id), VISIBLE_MS))
  }, [dismiss])
  useEffect(() => { const map = timers.current; return () => { map.forEach((t) => clearTimeout(t)); map.clear() } }, [])
  const value = useMemo(() => ({ success }), [success])
  return <ToastContext.Provider value={value}>
    {children}
    <div className="toast-region" role="status" aria-live="polite" aria-atomic="false" data-testid="toast-region">
      {toasts.map((t) => <div key={t.id} className="toast toast--success" data-testid="toast">
        <span>{t.text}</span>
        <button type="button" aria-label="إغلاق الإشعار" onClick={() => dismiss(t.id)}>×</button>
      </div>)}
    </div>
  </ToastContext.Provider>
}

export function useToast() {
  const ctx = useContext(ToastContext)
  return ctx ?? { success: () => undefined }
}
