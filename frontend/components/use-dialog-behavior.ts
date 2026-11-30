'use client'

import { useEffect, useRef, type RefObject } from 'react'
import { nextFocusIndex } from '@/lib/dialog-focus'

const FOCUSABLE = 'button:not(:disabled), input:not(:disabled), select:not(:disabled), textarea:not(:disabled), a[href], summary, [tabindex="0"]'

/**
 * Shared behaviour for Modal-like surfaces (StaffDialog, Drawer): Escape closes, Tab stays inside, focus never
 * escapes to the page behind, and focus returns on close.
 * `returnFocus` picks the element to focus on close (for example the POS search box); default is the opener.
 */
export function useDialogBehavior(box: RefObject<HTMLElement | null>, onClose: () => void, returnFocus?: () => HTMLElement | null) {
  const close = useRef(onClose)
  const back = useRef(returnFocus)
  useEffect(() => { close.current = onClose; back.current = returnFocus }, [onClose, returnFocus])
  useEffect(() => {
    const opener = document.activeElement as HTMLElement | null
    const node = box.current
    const hasConfirmation = () => !!document.querySelector('[role="alertdialog"][aria-modal="true"]')
    const controls = () => [...(node?.querySelectorAll<HTMLElement>(FOCUSABLE) ?? [])].filter((el) => el.getClientRects().length > 0)
    ;(controls()[0] ?? node)?.focus()
    // Name the dialog from its first heading (aria-labelledby) when it has one.
    const heading = node?.querySelector<HTMLElement>('h2, h1')
    if (node && heading) {
      if (!heading.id) heading.id = `dlg-title-${Math.random().toString(36).slice(2, 8)}`
      node.setAttribute('aria-labelledby', heading.id)
    }
    function key(event: KeyboardEvent) {
      if (hasConfirmation()) return
      if (event.key === 'Escape') { event.preventDefault(); event.stopPropagation(); close.current(); return }
      if (event.key === 'Tab') {
        const list = controls()
        if (!list.length) { event.preventDefault(); node?.focus(); return }
        event.preventDefault()
        const index = nextFocusIndex(list.length, list.indexOf(document.activeElement as HTMLElement), event.shiftKey)
        list[index].focus()
        return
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
      const target = back.current?.() ?? opener
      if (target?.isConnected) target.focus()
    }
  }, [box])
}
