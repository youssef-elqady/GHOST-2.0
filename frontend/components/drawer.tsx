'use client'

import { useRef, type ReactNode } from 'react'
import { X } from 'lucide-react'
import { createPortal } from 'react-dom'
import { useDialogBehavior } from '@/components/use-dialog-behavior'

/** Side drawer for "تفاصيل". Same keyboard and focus rules as StaffDialog. Secondary info goes in <DrawerMore>. */
export function Drawer({ title, onClose, children, returnFocus }: { title: string; onClose: () => void; children: ReactNode; returnFocus?: () => HTMLElement | null }) {
  const box = useRef<HTMLElement>(null)
  useDialogBehavior(box, onClose, returnFocus)
  return createPortal(<div className="drawer-backdrop" onClick={(e) => { if (e.target === e.currentTarget) onClose() }}>
    <aside className="drawer" ref={box} role="dialog" aria-modal="true" aria-label={title} tabIndex={-1} dir="rtl">
      <div className="drawer-header"><h2>{title}</h2><button type="button" className="icon-button" onClick={onClose} aria-label="إغلاق"><X size={18} /></button></div>
      <div className="drawer-body">{children}</div>
    </aside>
  </div>, document.body)
}

/** "عرض المزيد": collapsed secondary details inside a drawer. */
export function DrawerMore({ children, label = 'عرض المزيد' }: { children: ReactNode; label?: string }) {
  return <details className="drawer-more"><summary>{label}</summary><div>{children}</div></details>
}
