/*
 * The admin's tab strip (owner, 12 Dec 2026): a page opens in the tab he is already on, and a new tab appears only when he
 * presses + and picks the page himself. A page already open somewhere on the strip is switched to, never opened twice.
 *
 * Kept here as one function instead of a branch inside the component's effect, so the rule can be read and tested on its
 * own. The component owns the storage and the rendering; this owns only what the strip holds after a navigation.
 */
export type AdminTab = { href: string; label: string }

export const MAX_TABS = 10

export type TabStep = {
  /** The tabs the strip held before this navigation. */
  stored: AdminTab[]
  /** The page the app is on now. */
  current: string
  /** The label the route gives that page. */
  label: string
  /** True when the navigation came from the + menu, which is the only thing that adds a tab. */
  opened: boolean
  /** The tab the strip showed as active before this navigation. */
  active: string | null
}

/** What the strip holds after moving to `current`. */
export function nextTabs({ stored, current, label, opened, active }: TabStep): AdminTab[] {
  // Already open: switch to it and take the label the route just gave it.
  if (stored.some((t) => t.href === current)) return stored.map((t) => (t.href === current ? { href: current, label } : t))
  // The + menu is the one way to grow the strip; the oldest tab drops once it is full.
  if (opened) return [...stored, { href: current, label }].slice(-MAX_TABS)
  // A plain navigation: this page takes the place of the one he was on, so the strip keeps its order and its length.
  const at = stored.findIndex((t) => t.href === active)
  if (at >= 0) return stored.map((t, i) => (i === at ? { href: current, label } : t))
  if (stored.length > 0) return [...stored.slice(0, -1), { href: current, label }]
  return [{ href: current, label }]
}

/**
 * What the strip restores from storage on arrival (components/admin-tabs.tsx:19-31 and :80, suppression 3 of 7,
 * 21 Dec 2026). The stored value is whatever an earlier page of this tab wrote, so nothing about it is trusted: malformed
 * JSON, a value that is not a list, an entry that is not an admin page, and anything past the strip's limit are all dropped.
 */
export function parseStoredTabs(raw: string | null): AdminTab[] {
  if (!raw) return []
  let parsed: unknown
  try {
    parsed = JSON.parse(raw)
  } catch {
    return []
  }
  if (!Array.isArray(parsed)) return []
  return parsed
    .filter((t): t is AdminTab => typeof t === 'object' && t !== null && typeof (t as AdminTab).href === 'string' && typeof (t as AdminTab).label === 'string' && (t as AdminTab).href.startsWith('/admin'))
    .slice(0, MAX_TABS)
}

/** After a tab is closed: what is left, and the tab to fall back to. Null fallback means the admin home. */
export function tabAfterClose(stored: AdminTab[], closed: string): { tabs: AdminTab[]; fallback: string | null } {
  const tabs = stored.filter((t) => t.href !== closed)
  return { tabs, fallback: tabs[tabs.length - 1]?.href ?? null }
}
