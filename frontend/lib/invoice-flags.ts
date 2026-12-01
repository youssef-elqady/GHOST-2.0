/** Which noticeable colour an invoice row gets. Debt wins over discount because unpaid money needs attention first. */
export type InvoiceFlag = 'debt' | 'discount' | null
export function invoiceFlag(sale: { status: string; debtAmount?: number; discountAmount?: number }): InvoiceFlag {
  if (['Refunded', 'Voided'].includes(sale.status)) return null
  if ((sale.debtAmount ?? 0) > 0) return 'debt'
  if ((sale.discountAmount ?? 0) > 0) return 'discount'
  return null
}
export const invoiceFlagLabel: Record<Exclude<InvoiceFlag, null>, string> = { debt: 'عليها دين', discount: 'بخصم' }
