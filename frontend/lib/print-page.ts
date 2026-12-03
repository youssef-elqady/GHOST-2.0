/**
 * Print page size for a receipt slip.
 *
 * The app prints A4 reports and 80mm receipt slips from the same document, and a page context cannot depend on a CSS
 * class, so the receipt swaps the page size at print time: this adds `@page { size: 80mm 297mm; margin: 0 }` after the
 * global A4 rule (the later rule wins), prints, then removes it so reports stay A4.
 */
import { applyReceiptProfile } from '@/lib/print-profile'

export const RECEIPT_PAGE_STYLE_ID = 'ghost-receipt-page-size'

export function useReceiptPageSize() {
  if (typeof document === 'undefined') return () => undefined
  document.querySelectorAll<HTMLElement>('.invoice-sheet').forEach((sheet) => applyReceiptProfile(sheet))
  document.getElementById(RECEIPT_PAGE_STYLE_ID)?.remove()
  const style = document.createElement('style')
  style.id = RECEIPT_PAGE_STYLE_ID
  // 80mm roll width, no A4 scaling. The slip itself keeps 4mm side margins for the 72mm printable width.
  // Height is fixed rather than `auto`: measured in Chrome 157, `size: 80mm auto` is ignored and the page falls back to
  // letter, while a fixed height is honored. 297mm is taller than any normal slip, so nothing is cut; a roll printer
  // feeds by the paper sensor, and the browser adds no second page unless the slip itself is longer than that.
  style.textContent = '@page { size: 80mm 297mm; margin: 0; }'
  document.head.appendChild(style)
  return () => { style.remove() }
}
