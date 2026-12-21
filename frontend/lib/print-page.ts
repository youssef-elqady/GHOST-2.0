/**
 * Print page size for a receipt slip.
 *
 * The app prints A4 reports and 80mm receipt slips from the same document, and a page context cannot depend on a CSS
 * class, so the receipt swaps the page size at print time: this adds `@page { size: 80mm <measured height>; margin: 0 }` after the
 * global A4 rule (the later rule wins), prints, then removes it so reports stay A4.
 */
import { applyReceiptProfile } from '@/lib/print-profile'
import { pageHeightMm } from '@/lib/print-page-size'

/** Height of the tallest slip on the page in CSS pixels, from its laid-out size. */
function measureSlipHeightPx(): number {
  let tallest = 0
  document.querySelectorAll<HTMLElement>('.invoice-sheet').forEach((sheet) => {
    tallest = Math.max(tallest, sheet.getBoundingClientRect().height)
  })
  return tallest
}

export const RECEIPT_PAGE_STYLE_ID = 'ghost-receipt-page-size'

/**
 * Applies the 80mm receipt page size and returns the undo. It is a plain function, not a hook: it is called from the
 * click that prints, after the slip is on screen. The `use` prefix was a misnomer and made the lint rules treat four
 * print handlers as hook violations (21 Dec 2026).
 */
export function applyReceiptPageSize() {
  if (typeof document === 'undefined') return () => undefined
  document.querySelectorAll<HTMLElement>('.invoice-sheet').forEach((sheet) => applyReceiptProfile(sheet))
  document.getElementById(RECEIPT_PAGE_STYLE_ID)?.remove()
  const style = document.createElement('style')
  style.id = RECEIPT_PAGE_STYLE_ID
  // 80mm roll width, no A4 scaling, and the page is exactly as tall as the slip on screen: a 4-item receipt and a
  // 120-item invoice each print as ONE page of the right length, so nothing is split mid-row, the totals never land on a
  // second page, and a roll printer feeds only the paper the slip needs. A fixed 297mm height was measured to work but
  // leaves a hand's width of blank paper after every short receipt.
  // Chrome 157 ignores `size: 80mm auto` (it falls back to letter), so the height is measured and written as a number.
  const heightMm = pageHeightMm(measureSlipHeightPx())
  style.textContent = `@page { size: 80mm ${heightMm}mm; margin: 0; }`
  document.head.appendChild(style)
  return () => { style.remove() }
}
