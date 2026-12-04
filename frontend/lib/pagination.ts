/**
 * Page count for a list pager. The response is not always complete - a list endpoint that leaves out its own total, or
 * an older build answering a newer screen - and `Math.ceil(undefined / undefined)` prints "NaN / 1" on a money screen.
 * A count that is not a number falls back to the rows on screen, which is never worse than NaN.
 */
export function pageCount(
  total: number | null | undefined,
  pageSize: number | null | undefined,
  rowsOnPage = 0,
): number {
  const rows = Number.isFinite(rowsOnPage) ? Math.max(0, rowsOnPage) : 0
  const size = typeof pageSize === 'number' && Number.isFinite(pageSize) && pageSize > 0 ? pageSize : Math.max(1, rows)
  const count = typeof total === 'number' && Number.isFinite(total) ? Math.max(0, total) : rows
  return Math.max(1, Math.ceil(count / size))
}
