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

/**
 * The same figure the ledger already holds. The salary row arrives with `remaining` = المرتب − المدفوع − السلف, so the
 * screen reads that number instead of subtracting three figures it was handed again: two roundings of the same
 * arithmetic can differ by a piaster, and a piaster the owner cannot explain is worse than a figure he can. The
 * fallback keeps an older payload working and is the only place the subtraction happens in the browser.
 */
export function salaryLeftOfRow(row: { remaining?: number; monthlyAmount: number; paid: number; advances: number }): number {
  return typeof row.remaining === 'number' ? round2(row.remaining) : salaryLeft(row)
}

/** What completes the full salary, and what the ledger records after it, read from the row's own remaining. */
export function fullSalaryHandoverOfRow(row: { remaining?: number; monthlyAmount: number; paid: number; advances: number }): SalaryHandover {
  const left = salaryLeftOfRow(row)
  const handover = Math.max(0, left)
  return { handover, after: round2(left - handover) }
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

/**
 * The salary month a payment settles, sent as its own field (owner, 16 Dec 2026). It is never derived from the instant
 * the money left: the workers page can be showing November while the treasury pays in December, and a payment with no
 * month was counted against the month it was paid - so the month it belonged to kept its full remaining and could be
 * paid a second time. The server refuses to store a salary with no month; this is the month the screen means.
 */
export function fullSalaryBody(input: { month: string; amount: number; staffUserId: string; paidAt: string }) {
  return {
    category: 'مرتبات',
    amount: input.amount,
    paidAt: input.paidAt,
    source: 'Treasury' as const,
    staffUserId: input.staffUserId,
    note: `مرتب ${input.month}`,
    salaryMonth: input.month,
  }
}

/**
 * The month a salary typed on the expenses screen settles: the venue month of the day the admin says it was paid. Only
 * a salary has one - an advance and every other heading stay on the month they were paid in, which is what the ledger
 * counts them by. Null (not a guess) when the date is not a calendar day, so the server derives it instead.
 */
export function salaryMonthFor(category: string, paidOnYmd: string): string | null {
  if ((category ?? '').trim() !== 'مرتبات') return null
  const day = (paidOnYmd ?? '').trim()
  return /^\d{4}-\d{2}-\d{2}$/.test(day) ? day.slice(0, 7) : null
}
