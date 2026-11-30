'use client'

import { useEffect, useRef, type ReactNode } from 'react'

/** Staff dialogs keep scanner/keyboard input away from the page underneath. */
export function StaffDialog({ children, label, onClose }: { children: ReactNode; label: string; onClose: () => void }) {
  const box = useRef<HTMLDivElement>(null)
  const close = useRef(onClose)
  useEffect(() => { close.current = onClose }, [onClose])
  useEffect(() => {
    const opener = document.activeElement as HTMLElement | null
    const node = box.current
    const hasConfirmation = () => !!document.querySelector('[role="alertdialog"][aria-modal="true"]')
    const controls = () => [...(node?.querySelectorAll<HTMLElement>('button:not(:disabled), input:not(:disabled), select:not(:disabled), textarea:not(:disabled), a[href], [tabindex="0"]') ?? [])].filter((el) => el.getClientRects().length > 0)
    ;(controls()[0] ?? node)?.focus()
    function key(event: KeyboardEvent) {
      if (hasConfirmation()) return
      if (event.key === 'Escape') { event.preventDefault(); event.stopPropagation(); close.current(); return }
      if (event.key !== 'Tab') return
      const list = controls()
      if (!list.length) { event.preventDefault(); node?.focus(); return }
      const current = list.indexOf(document.activeElement as HTMLElement)
      if (current < 0 || (!event.shiftKey && current === list.length - 1) || (event.shiftKey && current === 0)) {
        event.preventDefault(); (event.shiftKey ? list[list.length - 1] : list[0]).focus()
      }
    }
    function focus(event: FocusEvent) {
      if (!hasConfirmation() && !node?.contains(event.target as Node)) (controls()[0] ?? node)?.focus()
    }
    document.addEventListener('keydown', key)
    document.addEventListener('focusin', focus)
    const previous = document.body.style.overflow
    document.body.style.overflow = 'hidden'
    return () => {
      document.removeEventListener('keydown', key); document.removeEventListener('focusin', focus)
      document.body.style.overflow = previous
      if (opener?.isConnected) opener.focus()
    }
  }, [])
  return <div className="modal-backdrop" onClick={(e) => { if (e.target === e.currentTarget) onClose() }}><div className="session-modal" ref={box} role="dialog" aria-modal="true" aria-label={label} tabIndex={-1}>{children}</div></div>
}
