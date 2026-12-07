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

/**
 * One cart line as the server priced it. The unit price comes from the quote, because that is the figure checkout will
 * charge: with the special-price box ticked it is below the shelf price, and a cart line showing the shelf price sits
 * beside a total that does not add up to it, a difference the cashier cannot explain to the customer. The line total
 * is multiplied here from the quantity on screen, so a quote that has not caught up with the last tap never leaves a
 * total that disagrees with the quantity printed next to it. Before the first quote arrives the shelf price is used,
 * the same fallback the total uses.
 */
export type QuotedLine = { unitPrice: number }
export type CartLineView = { unitPrice: number; lineTotal: number; specialPrice: boolean }

export function cartLineView(line: { quantity: number; salePrice: number }, quoted: QuotedLine | undefined): CartLineView {
  const unitPrice = quoted ? quoted.unitPrice : line.salePrice
  return {
    unitPrice,
    lineTotal: Math.round(unitPrice * line.quantity * 100) / 100,
    specialPrice: unitPrice < line.salePrice,
  }
}
