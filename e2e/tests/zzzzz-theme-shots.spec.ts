import { test, type Page } from '@playwright/test'
import { pw, settle } from './support/helpers'
import { mkdirSync, writeFileSync } from 'node:fs'

// Visual proof for the dark theme: screenshots, sideways-scroll check and a measured text contrast audit on every screen.
// Read-only. VARIANT names the output folder (before / after). Dark theme is forced through the same storage key the app uses.
const VARIANT = process.env.VARIANT ?? 'after'
const OUT = `test-results/theme-${VARIANT}`
const SIZES = [{ width: 1366, height: 768 }, { width: 1280, height: 720 }]
type Row = { size: string; page: string; sw: number; vw: number; offenders: string[]; worst: { ratio: number; need: number; text: string; sel: string; fg: string; bg: string }[]; min: number; checked: number }
const rows: Row[] = []

async function audit(page: Page) {
  return page.evaluate(() => {
    type C = [number, number, number, number]
    const parse = (s: string): C | null => {
      const m = s.match(/rgba?\(([^)]+)\)/); if (!m) return null
      const p = m[1].split(/[ ,/]+/).filter(Boolean).map(Number)
      return [p[0], p[1], p[2], p.length > 3 ? p[3] : 1]
    }
    const over = (f: C, b: C): C => { const a = f[3]; return [f[0] * a + b[0] * (1 - a), f[1] * a + b[1] * (1 - a), f[2] * a + b[2] * (1 - a), 1] }
    const lum = (c: C) => { const f = (v: number) => { v /= 255; return v <= 0.03928 ? v / 12.92 : Math.pow((v + 0.055) / 1.055, 2.4) }; return 0.2126 * f(c[0]) + 0.7152 * f(c[1]) + 0.0722 * f(c[2]) }
    const ratio = (a: C, b: C) => { const x = lum(a), y = lum(b); return (Math.max(x, y) + 0.05) / (Math.min(x, y) + 0.05) }
    const variantsFor = (el: Element): C[] => {
      const layers: C[][] = []
      let n: Element | null = el
      let opaque: C | null = null
      while (n) {
        const cs = getComputedStyle(n)
        const bg = parse(cs.backgroundColor)
        const img = cs.backgroundImage
        const stops = img && img !== 'none' ? (img.match(/rgba?\([^)]+\)/g) ?? []).map(parse).filter(Boolean) as C[] : []
        if (stops.length) layers.push(stops)
        if (bg && bg[3] > 0) { if (bg[3] >= 0.99 && !stops.some((s) => s[3] < 0.99)) { opaque = bg; break } layers.push([bg]) }
        if (stops.length && stops.every((s) => s[3] >= 0.99)) { opaque = null; break }
        n = n.parentElement
      }
      let vs: C[] = [opaque ?? [8, 6, 4, 1]]
      for (let i = layers.length - 1; i >= 0; i--) {
        const next: C[] = []
        for (const v of vs) for (const l of layers[i]) next.push(over(l, v))
        const seen = new Set<string>(); vs = next.filter((c) => { const k = c.map((x) => Math.round(x / 3)).join(','); if (seen.has(k)) return false; seen.add(k); return true }).slice(0, 12)
      }
      return vs
    }
    const alphaChain = (el: Element) => { let a = 1; let n: Element | null = el; while (n) { a *= Number(getComputedStyle(n).opacity); n = n.parentElement } return a }
    const out: { ratio: number; need: number; text: string; sel: string; fg: string; bg: string }[] = []
    let checked = 0
    const test = (el: Element, color: string, text: string, tag = '') => {
      const cs = getComputedStyle(el)
      const r = el.getBoundingClientRect()
      if (r.width < 2 || r.height < 2 || cs.visibility === 'hidden' || cs.display === 'none') return
      let fg = parse(color); if (!fg) return
      const op = alphaChain(el)
      const vs = variantsFor(el)
      let worst = 99; let wbg = ''
      for (const bg of vs) { const f = over([fg[0], fg[1], fg[2], fg[3] * op], bg); const q = ratio(f, bg); if (q < worst) { worst = q; wbg = bg.map((x) => Math.round(x)).join(',') } }
      checked++
      const size = parseFloat(cs.fontSize); const bold = Number(cs.fontWeight) >= 700
      const need = size >= 24 || (size >= 18.66 && bold) ? 3 : 4.5
      if (worst < need) out.push({ ratio: Math.round(worst * 100) / 100, need, text: text.slice(0, 40), sel: tag + el.tagName.toLowerCase() + '.' + String((el as HTMLElement).className).slice(0, 50), fg: color, bg: wbg })
    }
    const walker = document.createTreeWalker(document.body, NodeFilter.SHOW_TEXT)
    const seen = new Set<Element>()
    let t: Node | null
    while ((t = walker.nextNode())) {
      const txt = (t.textContent ?? '').trim(); const el = t.parentElement
      if (!txt || !el || seen.has(el) || ['SCRIPT', 'STYLE', 'NOSCRIPT', 'OPTION'].includes(el.tagName)) continue
      seen.add(el); test(el, getComputedStyle(el).color, txt)
    }
    document.querySelectorAll('input,textarea,select').forEach((el) => {
      const i = el as HTMLInputElement
      if (i.type === 'hidden' || i.type === 'checkbox' || i.type === 'radio') return
      if (i.value) test(el, getComputedStyle(el).color, i.value, 'value:')
      if (i.placeholder) test(el, getComputedStyle(el, '::placeholder').color, i.placeholder, 'placeholder:')
    })
    out.sort((a, b) => a.ratio - b.ratio)
    return { out: out.slice(0, 12), n: out.length, checked }
  })
}

async function shoot(page: Page, size: string, name: string, shot: boolean) {
  await settle(page); await page.waitForTimeout(500)
  const r = await page.evaluate(() => {
    const vw = document.documentElement.clientWidth; const bad: string[] = []
    document.querySelectorAll('body *').forEach((el) => { const b = el.getBoundingClientRect(); if (b.width > 0 && (b.right > vw + 1 || b.left < -1) && bad.length < 6) bad.push(`${el.tagName.toLowerCase()}.${String((el as HTMLElement).className).slice(0, 40)}`) })
    return { vw, sw: document.documentElement.scrollWidth, bad }
  })
  const a = await audit(page)
  rows.push({ size, page: name, sw: r.sw, vw: r.vw, offenders: r.bad, worst: a.out, min: a.out[0]?.ratio ?? 99, checked: a.checked, ...({ failing: a.n } as object) } as Row)
  if (shot) await page.screenshot({ path: `${OUT}/${size}-${name}.png`, fullPage: false })
}

for (const vp of SIZES) {
  const size = `${vp.width}x${vp.height}`
  test(`theme ${VARIANT} ${size}`, async ({ browser }) => {
    test.setTimeout(480_000); mkdirSync(OUT, { recursive: true })
    const shot = true
    const ctx = await browser.newContext({ viewport: vp })
    await ctx.addInitScript(() => window.localStorage.setItem('ghost-theme', 'dark'))
    const page = await ctx.newPage()
    await page.goto('/')
    await shoot(page, size, 'staff-login', shot)
    await page.getByPlaceholder('اسم المستخدم').fill('e2e_staff')
    await page.getByPlaceholder('كلمة المرور').fill(pw)
    await page.getByRole('button', { name: 'تسجيل الدخول' }).click()
    await page.getByText('E2E Staff').first().waitFor()
    await shoot(page, size, 'staff-home', shot)
    const navs: [string, RegExp][] = [['devices', /الأجهزة والجلسات/], ['pos', /الطلبات والمنتجات/], ['intake', /توريد المخزون/], ['invoices', /الفواتير والمدفوعات/], ['shift', /شيفتي/], ['drinks', /مشروباتي/], ['activity', /سجل نشاطي/]]
    for (const [key, re] of navs) {
      const b = page.getByRole('button', { name: re }).first()
      if (await b.count()) { await b.click({ timeout: 8000 }); await page.waitForTimeout(400); await shoot(page, size, `staff-${key}`, shot) }
    }
    // Open (never confirm) a staff dialog: the close-shift or any dialog a staff button opens, then Escape.
    const sh = page.getByRole('button', { name: /شيفتي/ }).first()
    if (await sh.count()) await sh.click().catch(() => undefined)
    await page.waitForTimeout(400)
    for (const re of [/إغلاق الشيفت|قفل الشيفت|اغلاق الشيفت/, /سحب|مسحوب/, /تسجيل/]) {
      const b = page.getByRole('button', { name: re }).first()
      if (await b.count() && await b.isEnabled().catch(() => false)) {
        await b.click({ timeout: 4000 }).catch(() => undefined); await page.waitForTimeout(600)
        if (await page.locator('[role=dialog],[aria-modal=true]').count()) { await shoot(page, size, 'staff-modal', shot); await page.keyboard.press('Escape'); break }
      }
    }
    await ctx.close()
    const actx = await browser.newContext({ viewport: vp })
    await actx.addInitScript(() => window.localStorage.setItem('ghost-theme', 'dark'))
    const a = await actx.newPage()
    await a.goto('/admin/login')
    await shoot(a, size, 'admin-login', shot)
    await a.getByPlaceholder('اسم المستخدم').fill('e2e_admin')
    await a.getByPlaceholder('كلمة المرور').fill(pw)
    await a.getByRole('button', { name: 'تسجيل الدخول' }).click()
    await a.waitForURL(/\/admin$/)
    await shoot(a, size, 'admin-overview', shot)
    for (const route of ['/analytics', '/debts', '/sales', '/expenses', '/catalog', '/products', '/ingredients', '/devices', '/reports', '/shifts', '/collections', '/profit', '/workers', '/employees', '/inventory', '/suppliers', '/sessions', '/special-prices', '/cash-reconciliation', '/attendance', '/tasks', '/users-roles', '/settings', '/audit-logs']) {
      await a.goto('/admin' + route)
      await shoot(a, size, 'admin' + route.replace('/', '-'), shot)
    }
    // A modal / drawer: the debt settle dialog, then the confirm dialog on the devices page when one is reachable.
    await a.goto('/admin/debts')
    await settle(a)
    const det = a.getByRole('button', { name: /تفاصيل وسداد/ }).first()
    for (const r of ['/sales', '/products']) {
      await a.goto('/admin' + r); await settle(a)
      const rb = a.locator('tbody tr').first().getByRole('button').first()
      if (await rb.count()) {
        await rb.click({ timeout: 6000 }).catch(() => undefined); await a.waitForTimeout(700)
        if (await a.locator('[role=dialog][aria-modal=true]').count()) { await shoot(a, size, 'admin-modal-drawer' + r.replace('/', '-'), shot); await a.keyboard.press('Escape'); break }
      }
    }
    await a.goto('/admin/devices'); await settle(a)
    const dd = a.getByRole('button', { name: /^تفاصيل$/ }).first()
    if (await dd.count()) { await dd.click({ timeout: 8000 }).catch(() => undefined); await a.waitForTimeout(600); await shoot(a, size, 'admin-modal-device-drawer', shot); await a.keyboard.press('Escape') }
    await a.goto('/admin/debts'); await settle(a)
    if (await det.count()) { await det.click({ timeout: 8000 }).catch(() => undefined); await a.waitForTimeout(600); await shoot(a, size, 'admin-modal-debt-detail', shot) }
    await actx.close()
    writeFileSync(`${OUT}/audit-${size}.json`, JSON.stringify(rows.filter((x) => x.size === size), null, 1))
  })
}
