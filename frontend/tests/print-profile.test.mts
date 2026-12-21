import test from 'node:test'
import { readFileSync } from 'node:fs'
import assert from 'node:assert/strict'
import { DEFAULT_RECEIPT_PROFILE, RECEIPT_PROFILES, RECEIPT_PROFILE_KEY, applyReceiptProfile, findReceiptProfile, readReceiptProfile, saveReceiptProfile } from '../lib/print-profile.ts'

test('every receipt profile fits an 80mm roll and has a sane cutter feed', () => {
  assert.ok(RECEIPT_PROFILES.length >= 4)
  const ids = new Set(RECEIPT_PROFILES.map((p) => p.id))
  assert.equal(ids.size, RECEIPT_PROFILES.length, 'profile ids must be unique')
  for (const p of RECEIPT_PROFILES) {
    assert.ok(p.widthMm >= 60 && p.widthMm <= 80, `${p.id} width ${p.widthMm}`)
    assert.ok(p.fontPt >= 9 && p.fontPt <= 14, `${p.id} font ${p.fontPt}`)
    assert.ok(p.marginMm >= 0 && p.marginMm <= 8, `${p.id} margin ${p.marginMm}`)
    assert.ok(p.feedMm >= 0 && p.feedMm <= 20, `${p.id} feed ${p.feedMm}`)
    assert.match(p.label, /^[\u0600-\u06FF0-9 .·]+$/, `${p.id} label must be Arabic`)
  }
})

test('an unknown or missing saved profile falls back to the default, never to nothing', () => {
  assert.equal(findReceiptProfile(null).id, DEFAULT_RECEIPT_PROFILE.id)
  assert.equal(findReceiptProfile('nope').id, DEFAULT_RECEIPT_PROFILE.id)
  assert.equal(findReceiptProfile('r72').widthMm, 72)
  assert.equal(readReceiptProfile().id, DEFAULT_RECEIPT_PROFILE.id)
})

test('the chosen profile is remembered on this PC and survives a broken storage', () => {
  const store = new Map<string, string>()
  ;(globalThis as unknown as { localStorage: unknown }).localStorage = {
    getItem: (k: string) => store.get(k) ?? null,
    setItem: (k: string, v: string) => { store.set(k, v) },
  }
  assert.equal(saveReceiptProfile('r80s').id, 'r80s')
  assert.equal(store.get(RECEIPT_PROFILE_KEY), 'r80s')
  assert.equal(readReceiptProfile().id, 'r80s')
  // storage that throws (private mode) must not break printing
  ;(globalThis as unknown as { localStorage: unknown }).localStorage = { getItem() { throw new Error('denied') }, setItem() { throw new Error('denied') } }
  assert.equal(readReceiptProfile().id, DEFAULT_RECEIPT_PROFILE.id)
  assert.equal(saveReceiptProfile('r72').id, 'r72')
  delete (globalThis as unknown as { localStorage?: unknown }).localStorage
})

test('the profile reaches the slip as the four custom properties the print stylesheet reads', () => {
  const set = new Map<string, string>()
  const element = { style: { setProperty: (k: string, v: string) => { set.set(k, v) } } } as unknown as HTMLElement
  applyReceiptProfile(element, findReceiptProfile('r72'))
  assert.equal(set.get('--rcpt-width'), '72mm')
  assert.equal(set.get('--rcpt-font'), '12px')
  assert.equal(set.get('--rcpt-pad'), '6mm')
  assert.equal(set.get('--rcpt-feed'), '6mm')
  applyReceiptProfile(null)
})

test('the roll page is exactly as tall as the slip, within what a printer can take', async () => {
  const { pageHeightMm } = await import('../lib/print-page-size.ts')
  // 96 CSS px = 1 inch = 25.4mm, rounded up so a sub-millimetre tail never spills onto a second page
  assert.equal(pageHeightMm(96), 26)
  assert.equal(pageHeightMm(378), 101) // 100.01mm rounds up
  assert.equal(pageHeightMm(1), 20)          // a nearly empty slip still gets a usable page
  assert.equal(pageHeightMm(0), 20)
  assert.equal(pageHeightMm(Number.NaN), 20)
  assert.equal(pageHeightMm(96 * 400), 3000) // clamped: no 10-metre page from a layout accident
})

test('the slip has no background watermark left to switch, and no gray to dither', async () => {
  const profile = await import('../lib/print-profile.ts')
  const names = Object.keys(profile)
  assert.equal(names.some((n) => /watermark/i.test(n)), false, 'the watermark switch is gone with the watermark')
  assert.equal(profile.RECEIPT_PROFILES.some((p: { id: string }) => p.id === 'r80nw'), false, 'no profile exists only to turn it off')
  // A thermal head prints black or nothing: the slip's own rules must carry no image, no opacity and no gray.
  const css = readFileSync(new URL('../app/globals.css', import.meta.url), 'utf8')
  const start = css.indexOf('/* Receipt slip: the layout the paper gets.')
  const end = css.indexOf('/* Admin content: one consistent look')
  const block = css.slice(start, end)
  assert.ok(start > 0 && end > start && block.length > 2000, 'the slip block was found')
  assert.doesNotMatch(block, /url\(/, 'no image behind the slip')
  assert.doesNotMatch(block, /opacity:/, 'no half tone behind the slip')
  const inks = new Set((block.match(/#[0-9a-fA-F]{3,6}/g) ?? []).map((h) => h.toLowerCase()))
  assert.deepEqual([...inks].filter((h) => h !== '#000' && h !== '#fff'), [], 'only black and white inks on the slip')
})
