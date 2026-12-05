import { chromium } from 'playwright'
const tok = (s) => s.split(' ').map((t,i)=>`<span data-i="${i}">${t}</span>`).join(' ')
const cases = [
  ['A dir=ltr "51 د 01 ث"', 'ltr', '51 د 01 ث'],
  ['B rtl "51 د 01 ث"', 'rtl', '51 د 01 ث'],
  ['C rtl "المتبقي 9 د 28 ث"', 'rtl', 'المتبقي 9 د 28 ث'],
  ['D rtl "المتبقي 09 د 28 ث"', 'rtl', 'المتبقي 09 د 28 ث'],
  ['E ltr "51 د 1 ث"', 'ltr', '51 د 1 ث'],
  ['F ltr "1 ث 51 د"', 'ltr', '1 ث 51 د'],
]
const body = cases.map(([label, dir, s]) => `<div>${label}: <span dir="${dir}" data-case="${label}">${tok(s)}</span></div>`).join('')
const b = await chromium.launch()
const p = await b.newPage({ viewport: { width: 700, height: 400 } })
await p.setContent(`<!doctype html><meta charset="utf-8"><body style="font-family:'IBM Plex Sans Arabic',Arial;font-size:22px;padding:16px">${body}</body>`)
const out = await p.evaluate(() => [...document.querySelectorAll('span[data-case]')].map(el => {
  const parts = [...el.querySelectorAll('span[data-i]')].map(s => ({ t: s.textContent, x: Math.round(s.getBoundingClientRect().x) }))
  return { label: el.dataset.case, visualLeftToRight: parts.sort((a,b)=>a.x-b.x).map(p=>p.t).join(' ') }
}))
console.log(JSON.stringify(out, null, 1))
await b.close()
