/** Pre-checkout price guard: compares what the cart shows with a freshly loaded product list. */
export type PricedLine = { id: string; name: string; salePrice: number }
export type PriceDrift = { missing: string[]; changed: string[] }

/**
 * Splits cart lines whose displayed price no longer matches the fresh list into:
 * - missing: the product is gone from the active list (deactivated or removed) - these must be
 *   removed from the cart, not repriced, because the server can no longer sell them;
 * - changed: the product is still sold but at a different price - these need a second confirm.
 * Prices are compared exactly: a product price is always a whole pound, so any difference is real.
 */
export function findPriceDrift(cart: PricedLine[], fresh: { id: string; salePrice: number }[]): PriceDrift {
  const freshById = new Map(fresh.map((p) => [p.id, p.salePrice]))
  const missing: string[] = []
  const changed: string[] = []
  for (const line of cart) {
    const price = freshById.get(line.id)
    if (price === undefined) missing.push(line.name)
    else if (price !== line.salePrice) changed.push(line.name)
  }
  return { missing, changed }
}
