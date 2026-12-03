'use client'

import { useRef, type ReactNode } from 'react'
import { ArrowRight } from 'lucide-react'
import { createPortal } from 'react-dom'
import { useDialogBehavior } from '@/components/use-dialog-behavior'

/**
 * A detail view. It used to slide in from the side; the owner ruled on 3 Dec 23:46 that nothing opens sideways, so it is a
 * full page now: the whole screen, a header with the way back, and ordinary page scrolling.
 */
export function Drawer({ title, onClose, children, returnFocus }: { title: string; onClose: () => void; children: ReactNode; returnFocus?: () => HTMLElement | null }) {
  const box = useRef<HTMLElement>(null)
  useDialogBehavior(box, onClose, returnFocus)
  return createPortal(<div className="drawer-backdrop" onClick={(e) => { if (e.target === e.currentTarget) onClose() }}>
    <aside className="drawer" ref={box} role="dialog" aria-modal="true" aria-label={title} tabIndex={-1} dir="rtl">
      <div className="drawer-header"><button type="button" className="secondary-button" onClick={onClose} aria-label="رجوع"><ArrowRight size={16} /> رجوع</button><h2>{title}</h2></div>
      <div className="drawer-body">{children}</div>
    </aside>
  </div>, document.body)
}

/** "عرض المزيد": collapsed secondary details inside a drawer. */
export function DrawerMore({ children, label = 'عرض المزيد' }: { children: ReactNode; label?: string }) {
  return <details className="drawer-more"><summary>{label}</summary><div>{children}</div></details>
}
