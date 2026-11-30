/**
 * Money totals are summed in whole piasters, never by adding floats.
 * Adding JSON numbers like 10.1 + 20.2 drifts (60.599999999999994), and a total row
 * that disagrees with its own lines by a piaster undermines trust in every report.
 *
 * Domain of exactness (from the backend code, pinned in tests/money-sum.test.mts):
 * every value this app sums is money with at most two decimals (prices are whole EGP
 * by rule BD-13, quantities on POS paths are whole, and every line total the server
 * emits is already rounded to 2 decimals - Sale.cs rounds each line AwayFromZero).
 * For such values Math.round(value * 100) is exact, so the sum is exact - not
 * approximately. A value with more than two decimals (only possible if a future UI
 * sends fractional quantities) is rounded per line to piasters, the same convention
 * the server applies per sale line; an exact half-piaster can then land one piaster
 * below the server's AwayFromZero result when its float64 representation undershoots
 * (1.005 * 100 is 100.49999999999999 in float64). That case is outside the inputs the current
 * UI can produce, and the server total remains the authority.
 */
export function sumMoney(values: Iterable<number>): number {
  let piasters = 0
  for (const value of values) piasters += Math.round(value * 100)
  return piasters / 100
}

/** Serializes a money value for export: exactly two decimals, computed via integer piasters. */
export function toMoney2(value: number): string {
  return (Math.round(value * 100) / 100).toFixed(2)
}
