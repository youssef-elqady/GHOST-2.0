/**
 * Paying a full month's salary when the worker earned less.
 *
 * The salary ledger holds one number per person per month: المرتب − المدفوع − السلف. The advances were already handed over
 * during the month, so the money that completes the full salary is what is left after them. Paying the full monthly amount
 * on top of the advances would hand the advance out twice and leave a negative remaining that nobody intended.
 *
 * These functions are the single source of both figures the screen prints and the amount the expense records, so the
 * wording and the ledger cannot drift apart.
 */

const round2 = (value: number) => Math.round(value * 100) / 100

export type SalaryHandover = { handover: number; after: number }

/**
 * What the month still owes on the full-salary basis: المرتب − المدفوع − السلف (owner, 11 Dec 2026: "اللي يظهر في الكارت
 * مرتبه كامل اللي يحدده الادمن مخصوم منه اللي سحبه"). Negative means he took more than the salary, and the card says so
 * instead of showing a number that cannot be paid. Nothing is carried to another month.
 */
export function salaryLeft(input: { monthlyAmount: number; paid: number; advances: number }): number {
  return round2(input.monthlyAmount - input.paid - input.advances)
}

export function fullSalaryHandover(input: { monthlyAmount: number; paid: number; advances: number }): SalaryHandover {
  const { monthlyAmount, paid, advances } = input
  const handover = Math.max(0, salaryLeft(input))
  const after = round2(monthlyAmount - (paid + handover) - advances)
  return { handover, after }
}

/**
 * The day rate is only a calculator (owner, 12 Dec 2026: "there is no day rate for an employee at all... if the day is
 * 200 it tells him the month is 6000"). It multiplies by the same 30 days the monthly formula uses
 * (WorkerPay.MonthDays on the server), and it never multiplies by attendance: the monthly figure is not a function of the
 * days that happened to be worked.
 */
export const PAY_MONTH_DAYS = 30

export function suggestedMonthly(dayRate: number): number {
  return round2(dayRate * PAY_MONTH_DAYS)
}
