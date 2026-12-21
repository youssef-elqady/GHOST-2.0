import type { MoneySource } from './api-expenses.ts'

/**
 * Where an expense can be paid from (owner, 16 Dec 2026, the final financial rules he set for the tests): the open
 * shift's drawer, or the admin's own pocket, which is a venue expense and a payable owed to him and moves no cash.
 * The treasury is not one of them. The screen used to offer «من الخزنة المحصّلة», and he recorded that as a Known
 * Product Gap that blocks financial acceptance, so the server refuses it too.
 *
 * There is no default: he decided that the admin must choose the source explicitly before saving, because a form that
 * arrives with «من برة» already picked records the expense as paid from his own pocket when nobody chose that.
 */
export type ExpenseSourceChoice = '' | 'Drawer' | 'Outside'

export type ExpenseSourceOption = { value: Exclude<ExpenseSourceChoice, ''>; label: string; hint: string }

export const EXPENSE_SOURCES: ExpenseSourceOption[] = [
  {
    value: 'Drawer',
    label: 'من درج الشيفت المفتوح',
    hint: 'بيخصم من الدرج، وبيظهر في إغلاق الشيفت. لازم الشيفت يكون مفتوح وفيه المبلغ.',
  },
  {
    value: 'Outside',
    label: 'دفعه الأدمن من ماله الشخصي — يُسجل مستحقًا له',
    hint: 'مفيش نقد بيخرج من الدرج، والمكان يبقى مدين لك بالمبلغ ده لحد ما تستلمه.',
  },
]

/** What the picker starts on: nothing chosen yet, so the save cannot guess where the money came from. */
export const NO_EXPENSE_SOURCE: ExpenseSourceChoice = ''

/**
 * Why this source cannot be saved, or null when it can. The treasury message is the same rule the server enforces, so a
 * screen that ever sends it again reads the same sentence as the API.
 */
export function expenseSourceProblem(source: string): string | null {
  if (!source) return 'اختر مصدر الدفع: من درج الشيفت، أو من مالك الشخصي.'
  if (source === 'Treasury') return 'المصروف مش بيتدفع من الخزنة. اختار درج الشيفت أو مالك الشخصي.'
  return null
}

/** How a source reads on a saved row. Rows paid from the treasury before the rule keep their own name: they are history. */
export function expenseSourceLabel(source: MoneySource): string {
  if (source === 'Drawer') return 'من الدرج'
  if (source === 'Treasury') return 'من الخزنة (قبل القاعدة)'
  return 'من ماله الشخصي'
}
