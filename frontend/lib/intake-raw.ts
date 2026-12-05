/**
 * توريد الخامات: how a raw material delivery is written down, as plain functions so the numbers can be tested without a
 * browser. The owner's four things (5 Dec 2026): الوزن الصافي, سعر العبوة, عدد العبوات أو القطع, والفلوس.
 *
 * Every shape resolves to the same two numbers the server stores: the quantity that enters stock in the product's own
 * unit (g / ml / قطعة), and what one of those units costs. The total paid is the money that leaves the drawer or goes on
 * the supplier's account, so it is never recomputed from the rounded unit cost.
 */

export type RawEntry = { quantity: number; unitCost: number; total: number }

const round = (value: number, places: number) => {
  const factor = 10 ** places
  return Math.round(value * factor) / factor
}

/** A package delivery: a number of packages, the net content of one package, and the price of one package. */
export function rawPackageEntry(packs: number, netPerPack: number, packPrice: number): RawEntry {
  const quantity = round(packs * netPerPack, 3)
  const total = round(packs * packPrice, 2)
  return { quantity, unitCost: quantity > 0 ? round(total / quantity, 4) : 0, total }
}

/**
 * The same delivery when the total net weight is known instead of the weight of one package (a sack weighed whole):
 * the package count still drives the money, so the total paid is packages × package price.
 */
export function rawTotalWeightEntry(packs: number, totalNet: number, packPrice: number): RawEntry {
  const quantity = round(totalNet, 3)
  const total = round(packs * packPrice, 2)
  return { quantity, unitCost: quantity > 0 ? round(total / quantity, 4) : 0, total }
}

/** A piece-counted delivery (cups, lids, straws): how many pieces and the price of one. */
export function rawPieceEntry(pieces: number, piecePrice: number): RawEntry {
  const quantity = round(pieces, 3)
  const total = round(pieces * piecePrice, 2)
  return { quantity, unitCost: quantity > 0 ? round(total / quantity, 4) : 0, total }
}

export type ReceiptKind = 'ingredients' | 'ready' | 'mixed'

/**
 * Which tab a past receipt belongs to, from the products on its lines. A receipt that holds both kinds is mixed and is
 * shown under both, because hiding it would lose money the cashier recorded.
 */
export function receiptKind(productIds: string[], isIngredient: (productId: string) => boolean | undefined): ReceiptKind {
  let ingredients = 0
  let ready = 0
  for (const id of productIds) {
    if (isIngredient(id) === true) ingredients += 1
    else ready += 1
  }
  if (ingredients === 0) return 'ready'
  return ready === 0 ? 'ingredients' : 'mixed'
}

/** Whether a receipt of this kind belongs on the tab being shown. */
export function receiptBelongsToTab(kind: ReceiptKind, tab: 'ingredients' | 'ready'): boolean {
  return kind === 'mixed' || kind === tab
}
