'use client'

import { createContext, useCallback, useContext, useEffect, useRef, useState, type ReactNode } from 'react'

export type ConfirmOptions = {
  title?: string
  message: string
  confirmLabel?: string
  cancelLabel?: string
  /** A destructive or hard-to-undo action: the safe button gets the focus and the confirm button is marked. */
  danger?: boolean
}

type Pending = ConfirmOptions & { resolve: (ok: boolean) => void }

const ConfirmContext = createContext<((options: ConfirmOptions) => Promise<boolean>) | null>(null)

/** In-app confirmation in the product's own look (RTL, Arabic buttons). Replaces the browser's native confirm box. */
export function ConfirmProvider({ children }: { children: ReactNode }) {
  const [pending, setPending] = useState<Pending | null>(null)
  const safeRef = useRef<HTMLButtonElement>(null)
  const okRef = useRef<HTMLButtonElement>(null)

  const confirm = useCallback((options: ConfirmOptions) => new Promise<boolean>((resolve) => {
    setPending((previous) => {
      previous?.resolve(false)
      return { ...options, resolve }
    })
  }), [])

  const close = useCallback((ok: boolean) => {
    setPending((current) => { current?.resolve(ok); return null })
  }, [])

  useEffect(() => {
    if (!pending) return
    const opener = document.activeElement as HTMLElement | null
    ;(pending.danger ? safeRef : okRef).current?.focus()
    function onKey(event: KeyboardEvent) {
      if (event.key === 'Escape') { event.preventDefault(); close(false) }
      if (event.key === 'Tab') {
        const buttons = [safeRef.current, okRef.current].filter(Boolean) as HTMLButtonElement[]
        if (!buttons.length) return
        const index = buttons.indexOf(document.activeElement as HTMLButtonElement)
        event.preventDefault()
        buttons[(index + (event.shiftKey ? buttons.length - 1 : 1)) % buttons.length].focus()
      }
    }
    document.addEventListener('keydown', onKey)
    return () => { document.removeEventListener('keydown', onKey); opener?.focus?.() }
  }, [pending, close])

  return <ConfirmContext.Provider value={confirm}>
    {children}
    {pending && <div className="ghost-confirm-backdrop" onMouseDown={(event) => { if (event.target === event.currentTarget) close(false) }}>
      <div className="ghost-confirm" role="alertdialog" aria-modal="true" aria-labelledby="ghost-confirm-title" aria-describedby="ghost-confirm-text" dir="rtl">
        <h2 id="ghost-confirm-title">{pending.title ?? 'تأكيد الإجراء'}</h2>
        <p id="ghost-confirm-text">{pending.message}</p>
        <div className="ghost-confirm-actions">
          <button ref={okRef} type="button" className={pending.danger ? 'ghost-confirm-ok danger' : 'ghost-confirm-ok'} data-testid="confirm-yes" onClick={() => close(true)}>{pending.confirmLabel ?? 'تأكيد'}</button>
          <button ref={safeRef} type="button" className="ghost-confirm-cancel" data-testid="confirm-no" onClick={() => close(false)}>{pending.cancelLabel ?? 'إلغاء'}</button>
        </div>
      </div>
    </div>}
  </ConfirmContext.Provider>
}

export function useConfirm() {
  const confirm = useContext(ConfirmContext)
  if (!confirm) throw new Error('ConfirmProvider is missing')
  return confirm
}
