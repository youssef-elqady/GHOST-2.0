/**
 * Receipt print profiles.
 *
 * A shop printer is only settled on the real machine, so the slip is printed through one of a few named profiles: the
 * owner prints a test slip with each, keeps the one that fits, and the choice is remembered on that PC only.
 * Everything is CSS on the slip itself; no server change, no dependency, and the slip's content and money never change.
 */
export type ReceiptProfile = {
  id: string
  label: string
  /** Printable content width inside the 80mm roll. */
  widthMm: number
  /** Base font size for the slip body. */
  fontPt: number
  /** Side margin for the slip. */
  marginMm: number
  /** Blank space after the slip, so the cutter does not cut through the text. */
  feedMm: number
  /** Force the faint ghost watermark off for this profile, whatever the switch says. Omitted means "follow the switch". */
  watermark?: boolean
}

export const RECEIPT_PROFILES: ReceiptProfile[] = [
  { id: 'r80', label: '80 مم · العرض كامل · خط عادي', widthMm: 80, fontPt: 12, marginMm: 3, feedMm: 6 },
  { id: 'r76', label: '80 مم · عرض 76 مم · خط عادي', widthMm: 76, fontPt: 12, marginMm: 4, feedMm: 6 },
  { id: 'r72', label: '80 مم · عرض 72 مم · خط عادي', widthMm: 72, fontPt: 12, marginMm: 6, feedMm: 6 },
  { id: 'r80s', label: '80 مم · العرض كامل · خط صغير', widthMm: 80, fontPt: 10.5, marginMm: 3, feedMm: 6 },
  { id: 'r80n', label: '80 مم · العرض كامل · هوامش ضيقة بدون مسافة قطع', widthMm: 80, fontPt: 12, marginMm: 1.5, feedMm: 0 },
  { id: 'r80f', label: '80 مم · العرض كامل · مسافة قطع كبيرة', widthMm: 80, fontPt: 12, marginMm: 3, feedMm: 12 },
  { id: 'r80nw', label: '80 مم · العرض كامل · بدون علامة مائية', widthMm: 80, fontPt: 12, marginMm: 3, feedMm: 6, watermark: false },
]

export const RECEIPT_PROFILE_KEY = 'ghost.receipt.profile'
/** The faint ghost behind the text. On by default, as the owner asked; thermal paper may dither it, so it can be turned off. */
export const RECEIPT_WATERMARK_KEY = 'ghost.receipt.watermark'
export const DEFAULT_RECEIPT_PROFILE = RECEIPT_PROFILES[0]

export function findReceiptProfile(id: string | null | undefined): ReceiptProfile {
  return RECEIPT_PROFILES.find((p) => p.id === id) ?? DEFAULT_RECEIPT_PROFILE
}

/** The profile saved on this PC, or the default one. Never throws (private mode, storage disabled). */
export function readReceiptProfile(): ReceiptProfile {
  if (typeof localStorage === 'undefined') return DEFAULT_RECEIPT_PROFILE
  try { return findReceiptProfile(localStorage.getItem(RECEIPT_PROFILE_KEY)) } catch { return DEFAULT_RECEIPT_PROFILE }
}

export function saveReceiptProfile(id: string): ReceiptProfile {
  const profile = findReceiptProfile(id)
  try { localStorage.setItem(RECEIPT_PROFILE_KEY, profile.id) } catch { /* storage unavailable: the default still prints */ }
  return profile
}

/** Whether the faint ghost behind the text prints: the profile can force it off, otherwise the saved switch decides. */
export function watermarkOn(profile: ReceiptProfile, switchOn = readReceiptWatermark()): boolean {
  return profile.watermark ?? switchOn
}

export function readReceiptWatermark(): boolean {
  if (typeof localStorage === 'undefined') return true
  try { return localStorage.getItem(RECEIPT_WATERMARK_KEY) !== 'off' } catch { return true }
}

export function saveReceiptWatermark(on: boolean): boolean {
  try { localStorage.setItem(RECEIPT_WATERMARK_KEY, on ? 'on' : 'off') } catch { /* storage unavailable: stays on */ }
  return on
}

/** Put the profile on the slip element; the print stylesheet reads these custom properties. */
export function applyReceiptProfile(element: HTMLElement | null, profile: ReceiptProfile = readReceiptProfile()) {
  if (!element) return
  element.style.setProperty('--rcpt-mark', watermarkOn(profile) ? '1' : '0')
  element.style.setProperty('--rcpt-width', `${profile.widthMm}mm`)
  element.style.setProperty('--rcpt-font', `${profile.fontPt}px`)
  element.style.setProperty('--rcpt-pad', `${profile.marginMm}mm`)
  element.style.setProperty('--rcpt-feed', `${profile.feedMm}mm`)
}
