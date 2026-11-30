'use client'

import { useRef, type ReactNode } from 'react'
import { useDialogBehavior } from '@/components/use-dialog-behavior'

/** Staff dialogs keep scanner/keyboard input away from the page underneath. See use-dialog-behavior. */
export function StaffDialog({ children, label, onClose, returnFocus }: { children: ReactNode; label: string; onClose: () => void; returnFocus?: () => HTMLElement | null }) {
  const box = useRef<HTMLDivElement>(null)
  useDialogBehavior(box, onClose, returnFocus)
  return <div className="modal-backdrop" onClick={(e) => { if (e.target === e.currentTarget) onClose() }}><div className="session-modal" ref={box} role="dialog" aria-modal="true" aria-label={label} tabIndex={-1}>{children}</div></div>
}
