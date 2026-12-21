import { test } from 'node:test'
import assert from 'node:assert/strict'
import { readFileSync } from 'node:fs'
import { fileURLToPath } from 'node:url'
import path from 'node:path'

// The receipt page rule is 80mm wide and as tall as the slip (owner, 21 Dec 2026). These tests hold the two halves of
// that: the rule follows the measured height instead of a fixed number, and only one receipt page rule exists.

const here = path.dirname(fileURLToPath(import.meta.url))
const pageLib = readFileSync(path.join(here, '..', 'lib', 'print-page.ts'), 'utf8')
const sheet = readFileSync(path.join(here, '..', 'components', 'invoice-sheet.tsx'), 'utf8')

test('the page rule is 80mm wide and as tall as the slip it measured', async () => {
  const { receiptPageRuleCss } = await import('../lib/print-page-size.ts')
  assert.equal(receiptPageRuleCss(101), '@page { size: 80mm 101mm; margin: 0; }')
  assert.equal(receiptPageRuleCss(568), '@page { size: 80mm 568mm; margin: 0; }')
})

test('the tallest slip wins, and a slip with no layout contributes nothing', async () => {
  const { tallestHeightPx } = await import('../lib/print-page-size.ts')
  const sheetOf = (height: number) => ({ getBoundingClientRect: () => ({ height }) })
  assert.equal(tallestHeightPx([sheetOf(0), sheetOf(812.5), sheetOf(400)]), 812.5)
  assert.equal(tallestHeightPx([sheetOf(0)]), 0)
  assert.equal(tallestHeightPx([sheetOf(Number.NaN)]), 0)
  assert.equal(tallestHeightPx([]), 0)
})

test('a slip measured as zero still prints on a usable page, never on a zero-height one', async () => {
  const { pageHeightMm, tallestHeightPx } = await import('../lib/print-page-size.ts')
  assert.equal(pageHeightMm(tallestHeightPx([{ getBoundingClientRect: () => ({ height: 0 }) }])), 20)
})

test('the slip is measured off screen at the roll width, not in place where it is display:none', () => {
  // The bug: .invoice-sheet is display:none outside print, so measuring it in place returned zero and every receipt
  // printed on the 20mm floor. The fix measures copies in a hidden box laid out at 80mm.
  assert.match(pageLib, /cloneNode\(true\)/)
  assert.match(pageLib, /left:-10000px/)
  assert.match(pageLib, /width:\$\{ROLL_WIDTH\}/)
  assert.match(pageLib, /copy\.style\.display = 'block'/)
  assert.match(pageLib, /box\.remove\(\)/)
})

test('the height written into the rule comes from the measurement, not a constant', () => {
  assert.match(pageLib, /const heightMm = pageHeightMm\(measureSlipHeightPx\(\)\)/)
  assert.match(pageLib, /style\.textContent = receiptPageRuleCss\(heightMm\)/)
  assert.doesNotMatch(pageLib, /size: 80mm 297mm/)
})

test('the slip component carries no page rule of its own, so nothing overrides the measured one', () => {
  assert.doesNotMatch(sheet, /@page/)
})

test('a long slip gets a page as tall as itself, not a fixed number', async () => {
  // 812.5 CSS px is a stand-in for a 40-line slip: the point is the arithmetic from the measured height to the rule,
  // which is what the fix restores. The real height comes from the rendered slip, not from this figure.
  const { pageHeightMm, receiptPageRuleCss } = await import('../lib/print-page-size.ts')
  assert.equal(pageHeightMm(812.5), 215)
  assert.equal(receiptPageRuleCss(pageHeightMm(812.5)), '@page { size: 80mm 215mm; margin: 0; }')
  assert.equal(receiptPageRuleCss(pageHeightMm(300)), '@page { size: 80mm 80mm; margin: 0; }')
})

test('the slip pins its own type metrics, so the measured box and the printed box are the same box', () => {
  // Unpinned, the rows laid out at 12px on screen and 14px in print (and the block headings 12px against 15px), which
  // made every measured height 18mm short and clipped the closing lines on a roll printer. The slip's own rules now
  // carry the size, so no media query decides it.
  const css = readFileSync(path.join(here, '..', 'app', 'globals.css'), 'utf8')
  assert.match(css, /\.invoice-sheet \.invoice-row\{[^}]*font-size:12\.5px/)
  assert.match(css, /\.invoice-sheet \.invoice-row\{[^}]*line-height:1\.55/)
  assert.match(css, /\.invoice-sheet \.invoice-block h3\{[^}]*font-size:13\.5px/)
  // The heading margin too: the printed slip sits inside .admin-page-content, whose h3 rule gives 24px/10px, while
  // the measured copy sat at body level and took the slip's own margin. The exact figures are pinned here so a silent
  // change to the slip's type cannot reintroduce the shortfall.
  assert.match(css, /\.invoice-sheet \.invoice-block h3\{[^}]*margin:0 0 1\.6mm/)
})

test('printing a receipt takes the rest of the page out of the document, so no blank page follows', () => {
  // visibility:hidden keeps the layout: the screen behind the slip still filled the page, and a short receipt printed a
  // second, empty page. The slip's ancestors stay, everything beside it leaves the flow.
  const css = readFileSync(path.join(here, '..', 'app', 'globals.css'), 'utf8')
  assert.ok(css.includes('body.receipt-printing :not(.print-only, .print-only *):not(:has(.print-only)) {display:none !important}'))
  assert.ok(css.includes('body.receipt-printing {min-height:0 !important;height:auto !important'))
})
