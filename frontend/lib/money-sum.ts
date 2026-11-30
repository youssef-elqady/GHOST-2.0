/**
 * Money totals are summed in whole piasters, never by adding floats.
 * Adding JSON numbers like 10.1 + 20.2 drifts (60.599999999999994), and a total row
 * that disagrees with its own lines by a piaster undermines trust in every report.
 * Values arrive with at most two decimals (money) or three (quantities are not money);
 * rounding each to piasters before summing keeps the total exact.
 */
export function sumMoney(values: Iterable<number>): number {
  let piasters = 0
  for (const value of values) piasters += Math.round(value * 100)
  return piasters / 100
}
