/**
 * Height of the roll page for a receipt slip, from the slip's laid-out height in CSS pixels.
 *
 * Kept separate and dependency-free so it can be tested without a browser. 96 CSS px = 1 inch = 25.4mm, rounded up so a
 * sub-millimetre tail never spills onto a second page; clamped so a layout accident cannot ask for a ten-metre page.
 */
export function pageHeightMm(px: number): number {
  if (!Number.isFinite(px) || px <= 0) return 20
  return Math.min(3000, Math.max(20, Math.ceil((px / 96) * 25.4)))
}

/**
 * Tallest height in CSS pixels among the slips handed in, or zero when none of them has a layout.
 *
 * Separate from the DOM so the measuring rule can be tested without a browser: the bug this fixes was a slip that
 * measured zero because it was display:none outside print, and the page rule then fell back to its 20mm floor.
 */
export function tallestHeightPx(sheets: Iterable<{ getBoundingClientRect(): { height: number } }>): number {
  let tallest = 0
  for (const sheet of sheets) {
    const height = sheet.getBoundingClientRect().height
    if (Number.isFinite(height) && height > tallest) tallest = height
  }
  return tallest
}

/** The one receipt page rule: 80mm of roll, as tall as the slip it is printing. */
export function receiptPageRuleCss(heightMm: number): string {
  return `@page { size: 80mm ${heightMm}mm; margin: 0; }`
}
