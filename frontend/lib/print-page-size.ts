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
