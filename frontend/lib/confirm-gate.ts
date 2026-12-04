/*
 * Confirm may only be pressed when the server's total for this sale is in hand (reviewer #2, 4 Dec 2026). When the quote
 * failed the screen fell back to a products-only figure and the cashier took that as the amount due, which is wrong
 * whenever a session's play time or a discount is part of the sale.
 */
export type ConfirmGateInput = {
  hasShift: boolean
  hasLines: boolean
  discountValid: boolean
  shortPay: boolean
  allowDebt: boolean
  quoteReady: boolean
  quoteFailed: boolean
}

/** Why confirm is unavailable, in the cashier's words, or null when the sale may be confirmed. */
export function confirmBlockedReason(input: ConfirmGateInput): string | null {
  if (!input.hasShift) return 'افتح شيفت أولًا قبل البيع.'
  if (!input.hasLines) return 'السلة فاضية.'
  if (!input.discountValid) return 'راجع الخصم: النسبة أو المبلغ أو السبب غير مكتمل.'
  if (input.quoteFailed) return 'تعذر حساب الإجمالي من النظام. اضغط إعادة المحاولة قبل تأكيد البيع، حتى لا تأخذ مبلغًا غير صحيح.'
  if (!input.quoteReady) return 'انتظر حتى يظهر الإجمالي المستحق من النظام.'
  if (input.shortPay && !input.allowDebt) return 'المبلغ المستلم أقل من الإجمالي: اضغط «دين» لتسجيل الباقي على العميل، أو أكمل المبلغ.'
  return null
}
