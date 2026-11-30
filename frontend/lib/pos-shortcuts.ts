export type PosShortcut = 'search' | 'confirm' | 'clear'

type KeyLike = { key: string; ctrlKey?: boolean; altKey?: boolean; metaKey?: boolean; shiftKey?: boolean; repeat?: boolean; defaultPrevented?: boolean }

/**
 * Function keys only, so typing and barcode scanner input (printable characters plus Enter) is never captured.
 * Nothing here pays: F9 only moves focus to the confirm button. A modal dialog owns the keyboard while it is open.
 */
export function posShortcut(e: KeyLike, modalOpen: boolean): PosShortcut | null {
  if (modalOpen || e.defaultPrevented || e.repeat || e.ctrlKey || e.altKey || e.metaKey || e.shiftKey) return null
  if (e.key === 'F2') return 'search'
  if (e.key === 'F9') return 'confirm'
  if (e.key === 'Escape') return 'clear'
  return null
}
