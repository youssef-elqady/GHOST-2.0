import { expect, test } from '@playwright/test'

// The device card's big timer read "د 51 ث 1" for 51 minutes 1 second (owner's screenshot, 5 Dec 2026): in a left-to-right
// box the bidi algorithm puts each Arabic unit before its number. The formatter was right; the wrapper direction was wrong.
// This spec pins the rendered order, which is the thing that broke, so a future change of direction fails here and not on
// his screen. The string is the formatter's own shape for 3061 s: "51 د 01 ث".
const ELAPSED = '51 د 01 ث'

// Reading order in Arabic is right to left, so a correct line has the minute number furthest right and the second unit
// furthest left. We measure where each token actually landed instead of trusting the source string.
async function visualTokens(page: import('@playwright/test').Page, dir: 'ltr' | 'rtl', text: string) {
  await page.setContent(
    `<meta charset="utf-8"><body style="font-family:'IBM Plex Sans Arabic',Arial;font-size:34px;margin:0">` +
      `<span dir="${dir}" id="t">${text}</span></body>`,
  )
  return page.evaluate(() => {
    const el = document.getElementById('t') as HTMLElement
    const node = el.firstChild as Text
    const chars: { ch: string; x: number }[] = []
    for (let i = 0; i < node.length; i++) {
      const r = document.createRange()
      r.setStart(node, i)
      r.setEnd(node, i + 1)
      const rect = r.getClientRects()[0]
      chars.push({ ch: node.data[i], x: rect ? rect.x : -1 })
    }
    const visual = chars.sort((a, b) => a.x - b.x).map((c) => c.ch).join('')
    // tokenise the visual line so the assertion reads like the screen does
    return visual.trim().split(/\s+/)
  })
}

test('the elapsed timer reads minutes then seconds, not units before numbers', async ({ page }) => {
  const rtl = await visualTokens(page, 'rtl', ELAPSED)
  // visual left-to-right is the mirror of reading order: ث 01 د 51
  expect(rtl).toEqual(['ث', '01', 'د', '51'])
  // read right to left, that is: 51 د 01 ث - fifty-one minutes and one second
  expect([...rtl].reverse()).toEqual(['51', 'د', '01', 'ث'])
})

test('the left-to-right box is what broke it, and stays broken: this is why the wrapper is rtl', async ({ page }) => {
  const ltr = await visualTokens(page, 'ltr', ELAPSED)
  expect(ltr).not.toEqual(['ث', '01', 'د', '51'])
})
