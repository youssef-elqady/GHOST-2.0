/** Pure helpers for dialogs and drawers: focus wrapping. */

/** Next focus position inside a trapped container. `current` is -1 when focus is outside the list. */
export function nextFocusIndex(count: number, current: number, backwards: boolean): number {
  if (count <= 0) return -1
  if (current < 0) return backwards ? count - 1 : 0
  if (backwards) return current === 0 ? count - 1 : current - 1
  return current === count - 1 ? 0 : current + 1
}
