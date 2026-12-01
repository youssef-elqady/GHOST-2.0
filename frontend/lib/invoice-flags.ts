/** Which noticeable colour an invoice row gets. Debt wins first (unpaid money needs attention), then special price, then discount. */
export type InvoiceFlag = 'debt' | 'special' | 'discount' | null
export function invoiceFlag(sale: { status: string; debtAmount?: number; discountAmount?: number; isSpecialPrice?: boolean }): InvoiceFlag {
  if (['Refunded', 'Voided'].includes(sale.status)) return null
  if ((sale.debtAmount ?? 0) > 0) return 'debt'
  if (sale.isSpecialPrice) return 'special'
  if ((sale.discountAmount ?? 0) > 0) return 'discount'
  return null
}
export const invoiceFlagLabel: Record<Exclude<InvoiceFlag, null>, string> = { debt: 'عليها دين', special: 'سعر خاص', discount: 'بخصم' }
