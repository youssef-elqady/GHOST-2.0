/*
 * The checkout key has to survive a reload (reviewer #2, 4 Dec 2026). It used to be made once per mount, so a cashier who
 * reloaded after a lost response sent the same sale with a NEW key, and the server - correctly - recorded it twice.
 *
 * The key is now kept in sessionStorage together with a fingerprint of what is being sold. Same sale, same key, so the
 * second attempt returns the first invoice instead of billing again. A different cart, customer, price mode or discount is
 * a different sale and gets a new key. A finished sale clears the key.
 */
export type KeyStorage = { getItem(key: string): string | null; setItem(key: string, value: string): void; removeItem(key: string): void }

export const CHECKOUT_KEY_STORAGE = 'ghost-pos-checkout-key'

export type SaleShape = {
  items: { productId: string; quantity: number }[]
  sessionId?: string | null
  customerId?: string | null
  special?: boolean
  discount?: { type: string; value: number; reason: string } | null
}

/** Everything that makes this a different sale. Order of the lines never matters; the quantities do. */
export function cartFingerprint(sale: SaleShape): string {
  const items = [...sale.items].sort((a, b) => (a.productId < b.productId ? -1 : a.productId > b.productId ? 1 : 0)).map((i) => `${i.productId}x${i.quantity}`).join(',')
  const discount = sale.discount ? `${sale.discount.type}:${sale.discount.value}:${sale.discount.reason.trim()}` : ''
  return [items, sale.sessionId ?? '', sale.customerId ?? '', sale.special ? 'special' : 'normal', discount].join('|')
}

/** The key a previous mount already used for this exact sale, or null. */
export function loadCheckoutKey(storage: KeyStorage | null, fingerprint: string): string | null {
  if (!storage) return null
  try {
    const raw = storage.getItem(CHECKOUT_KEY_STORAGE)
    if (!raw) return null
    const parsed = JSON.parse(raw) as { fingerprint?: string; key?: string }
    return parsed.fingerprint === fingerprint && parsed.key ? parsed.key : null
  } catch {
    return null
  }
}

export function saveCheckoutKey(storage: KeyStorage | null, fingerprint: string, key: string): void {
  if (!storage) return
  try { storage.setItem(CHECKOUT_KEY_STORAGE, JSON.stringify({ fingerprint, key })) } catch { /* storage full or blocked: the key still lives in memory for this mount */ }
}

export function clearCheckoutKey(storage: KeyStorage | null): void {
  if (!storage) return
  try { storage.removeItem(CHECKOUT_KEY_STORAGE) } catch { /* nothing to clear */ }
}

/**
 * The key to bill this sale with: the one an earlier mount used for the same sale, else a fresh one which is kept for the
 * next mount. A reload therefore retries with the key the server already saw.
 */
export function checkoutKeyFor(storage: KeyStorage | null, fingerprint: string, create: () => string): string {
  const existing = loadCheckoutKey(storage, fingerprint)
  if (existing) return existing
  const key = create()
  saveCheckoutKey(storage, fingerprint, key)
  return key
}
