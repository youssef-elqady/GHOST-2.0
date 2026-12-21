/**
 * Print page size for a receipt slip.
 *
 * The app prints A4 reports and 80mm receipt slips from the same document, and a page context cannot depend on a CSS
 * class, so the receipt swaps the page size at print time: this adds `@page { size: 80mm <measured height>; margin: 0 }` after the
 * global A4 rule (the later rule wins), prints, then removes it so reports stay A4. It is the only receipt page rule:
 * the slip component used to carry a second one (80mm by a fixed 297mm) that overrode this measurement.
 */
import { applyReceiptProfile } from '@/lib/print-profile'
import { pageHeightMm, receiptPageRuleCss, tallestHeightPx } from '@/lib/print-page-size'

/** The roll's printable width, used to lay the measuring copy out at the width it will really print at. */
const ROLL_WIDTH = '80mm'

/**
 * Height of the tallest slip in CSS pixels, measured where the slip actually has a layout.
 *
 * Outside print the slip is display:none, so measuring it in place returns zero and the page rule fell back to its 20mm
 * floor on every receipt, long or short (found in the owner's review, 21 Dec 2026). The slips are therefore measured as
 * copies laid out off screen at the roll's width: same markup, same classes, same profile variables, so the height is the
 * height they print at. The copies are removed before printing.
 */
function measureSlipHeightPx(): number {
  if (typeof document === 'undefined') return 0
  const sheets = Array.from(document.querySelectorAll<HTMLElement>('.invoice-sheet'))
  if (sheets.length === 0) return 0

  const box = document.createElement('div')
  box.setAttribute('aria-hidden', 'true')
  box.style.cssText = `position:fixed;left:-10000px;top:0;width:${ROLL_WIDTH};visibility:hidden;pointer-events:none;`
  const copies = sheets.map((sheet) => {
    const copy = sheet.cloneNode(true) as HTMLElement
    copy.style.display = 'block'
    box.appendChild(copy)
    return copy
  })
  document.body.appendChild(box)
  try {
    return tallestHeightPx(copies)
  } finally {
    box.remove()
  }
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
  // 80mm roll width, no A4 scaling, and the page is exactly as tall as the slip: a 4-item receipt and a 40-item invoice
  // each print as ONE page of the right length, so nothing is split mid-row, the totals never land on a second page, and
  // a roll printer feeds only the paper the slip needs. A fixed height was measured to work but leaves a hand's width of
  // blank paper after every short receipt.
  // Chrome 157 ignores `size: 80mm auto` (it falls back to letter), so the height is measured and written as a number.
  const heightMm = pageHeightMm(measureSlipHeightPx())
  const style = document.createElement('style')
  style.id = RECEIPT_PAGE_STYLE_ID
  style.textContent = receiptPageRuleCss(heightMm)
  document.head.appendChild(style)
  return () => { style.remove() }
}
