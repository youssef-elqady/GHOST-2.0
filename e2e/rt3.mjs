import { chromium } from 'playwright'
const cases = [
  ['A ltr 51 d 01 s', 'ltr', '51 د 01 ث'],
  ['B rtl 51 d 01 s', 'rtl', '51 د 01 ث'],
  ['C rtl label 9 d 28 s', 'rtl', 'المتبقي 9 د 28 ث'],
  ['D rtl label 09 d 28 s', 'rtl', 'المتبقي 09 د 28 ث'],
  ['E ltr 51 d 1 s', 'ltr', '51 د 1 ث'],
]
const body = cases.map(([label, dir, s], i) => `<div style="margin:6px 0"><span style="font-size:12px;color:#555">${label}: </span><b id="c${i}" dir="${dir}" style="font-size:24px">${s}</b></div>`).join('')
const b = await chromium.launch()
const p = await b.newPage({ viewport: { width: 700, height: 300 } })
await p.setContent(`<!doctype html><meta charset="utf-8"><body style="font-family:'IBM Plex Sans Arabic',Arial;padding:16px">${body}</body>`)
const out = await p.evaluate((n) => {
  const res = []
  for (let i = 0; i < n; i++) {
    const el = document.getElementById('c' + i)
    const node = el.firstChild
    const chars = []
    for (let k = 0; k < node.length; k++) {
      const r = document.createRange(); r.setStart(node, k); r.setEnd(node, k + 1)
      const rect = r.getClientRects()[0]
      chars.push({ ch: node.data[k], x: rect ? Math.round(rect.x) : -1 })
    }
    res.push({ el: el.textContent, dir: el.dir, visual: chars.sort((a,b)=>a.x-b.x).map(c=>c.ch).join('') })
  }
  return res
}, cases.length)
console.log(JSON.stringify(out, null, 1))
await b.close()
