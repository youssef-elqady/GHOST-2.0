/**
 * The debt tick on the payment screen belongs to the amounts it was given for: any change of the received amount or of the
 * total clears it (components/staff-pos.tsx:224, suppression 4 of 7, 21 Dec 2026). Received is the raw text in the field,
 * not a parsed number, so "100" and "100." are different amounts to this rule even though both parse to 100.
 *
 * The effect watches this key, so the key must change exactly when one of the two amounts changes and never otherwise.
 */
export function debtAmountKey(received: string, dueTotal: number): string {
  return JSON.stringify([received, dueTotal])
}
