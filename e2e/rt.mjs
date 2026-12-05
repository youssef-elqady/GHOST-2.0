import { chromium } from 'playwright'
const html = `<!doctype html><meta charset="utf-8"><body style="font-family:'IBM Plex Sans Arabic',Arial;background:#fff;padding:20px">
<div dir="rtl" style="font-size:15px;margin-bottom:8px">A: big timer as coded, wrapper dir=ltr, string "51 د 01 ث"</div>
<div dir="rtl"><span dir="ltr"><b style="font-size:34px">51 د 01 ث</b></span></div>
<div dir="rtl" style="font-size:15px;margin:14px 0 8px">B: same string, no wrapper (rtl)</div>
<div dir="rtl"><b style="font-size:34px">51 د 01 ث</b></div>
<div dir="rtl" style="font-size:15px;margin:14px 0 8px">C: remaining line, dir=rtl, "المتبقي 9 د 28 ث" (formatSpan)</div>
<div dir="rtl" style="font-size:15px">المتبقي 9 د 28 ث</div>
<div dir="rtl" style="font-size:15px;margin:14px 0 8px">D: remaining line, dir=rtl, "المتبقي 09 د 28 ث" (padded minutes)</div>
<div dir="rtl" style="font-size:15px">المتبقي 09 د 28 ث</div>
<div dir="rtl" style="font-size:15px;margin:14px 0 8px">E: big timer string without padding "51 د 1 ث" in dir=ltr</div>
<div dir="rtl"><span dir="ltr"><b style="font-size:34px">51 د 1 ث</b></span></div>
<div dir="rtl" style="font-size:15px;margin:14px 0 8px">F: reversed source "1 ث 51 د" in dir=ltr wrapper</div>
<div dir="rtl"><span dir="ltr"><b style="font-size:34px">1 ث 51 د</b></span></div>
</body>`
const b = await chromium.launch()
const p = await b.newPage({ viewport: { width: 560, height: 620 } })
await p.setContent(html)
await p.screenshot({ path: '/downloads/timer-render.png' })
for (const sel of ['div[dir=rtl] > span[dir=ltr] > b', 'div[dir=rtl] > b']) {
  const t = await p.$$eval(sel, els => els.map(e => ({ text: e.textContent, w: Math.round(e.getBoundingClientRect().width) })))
  console.log(sel, JSON.stringify(t))
}
await b.close()
