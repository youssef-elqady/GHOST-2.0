/** Arabic names, severities and target pages of the Admin alerts. Shared by the dashboard panel and the notification bell. */
export const ALERT_AR: Record<string, string> = {
  CashShortage: 'عجز في الخزينة', CashSurplus: 'زيادة في الخزينة', RepeatedCancellations: 'إلغاءات متكررة', LargeDiscount: 'خصم كبير', LargeWithdrawal: 'سحب نقدي كبير', StocktakeLoss: 'فرق جرد',
  BackupFailed: 'فشل النسخ الاحتياطي', ExternalBackupFailed: 'فشل النسخ الخارجي', OutageReviewPending: 'انقطاع بانتظار المراجعة', OutageAutoClosed: 'جلسة أُغلقت بعد انقطاع الكهرباء', CompletedSessionNotInvoiced: 'جلسة منتهية بلا فاتورة', PausedSessionTooLong: 'جلسة موقوفة مؤقتًا لفترة طويلة', RefundedSessionInvoice: 'استرداد فاتورة جلسة', StaffRefund: 'مرتجع من الكاشير', LargeDebt: 'دين كبير على عميل', ManyDebtsInShift: 'ديون كثيرة في شيفت واحد', LowStock: 'مخزون قليل', SessionOverTime: 'جلسة تجاوزت وقتها', CancelledDrinksWaiting: 'مشروبات جلسة ملغية لم تُحاسب',
}
export const SEVERITY_AR: Record<string, string> = { Info: 'معلومة', Warning: 'تنبيه', Critical: 'حرج' }
export const ALERT_ROUTE: Record<string, string> = { CashShortage: '/admin/cash-reconciliation', CashSurplus: '/admin/cash-reconciliation', CompletedSessionNotInvoiced: '/admin/sessions', RefundedSessionInvoice: '/admin/sales', StaffRefund: '/admin/sales', StocktakeLoss: '/admin/inventory', LargeDiscount: '/admin/sales', LargeWithdrawal: '/admin/shifts', PausedSessionTooLong: '/admin/sessions', OutageReviewPending: '/admin/sessions', OutageAutoClosed: '/admin/sessions', RepeatedCancellations: '/admin/shifts', LargeDebt: '/admin/debts', ManyDebtsInShift: '/admin/debts', LowStock: '/admin/inventory', SessionOverTime: '/admin/sessions', CancelledDrinksWaiting: '/admin/sessions', BackupFailed: '/admin/settings', ExternalBackupFailed: '/admin/settings' }

/** One readable line for an alert, with no codes. `money` formats amounts. */
export function alertText(a: { type: string; staffName: string | null; amount: number; detail: string | null }, money: (v: number) => string): string {
  if (a.type === 'CashSurplus') return `شيفت ${a.staffName ?? ''} أغلق بزيادة ${money(a.amount)}`
  if (a.type === 'OutageReviewPending') return `جلسة ${a.detail ?? ''} بانتظار اعتماد المدير بعد انقطاع الكهرباء`.replace('جلسة  ', 'جلسة ')
  if (a.type === 'OutageAutoClosed') return `جلسة ${a.detail ?? ''} أُغلقت تلقائيًا عند آخر لحظة قبل انقطاع الكهرباء (وقت الانقطاع غير محسوب)`.replace('جلسة  ', 'جلسة ')
  if (a.type === 'PausedSessionTooLong') return `جلسة ${a.detail ?? ''} موقوفة منذ ${Math.round(a.amount)} دقيقة`.replace('جلسة  ', 'جلسة ')
  if (a.type === 'StaffRefund') { const [inv, items, why] = (a.detail ?? '').split('\u2502'); return `${a.staffName ?? 'الكاشير'} رجّع فاتورة ${inv ?? ''} (${items ?? ''}) بمبلغ ${money(a.amount)} · السبب: ${why ?? ''}` }
  if (a.type === 'LowStock') return `مخزون قليل: ${Math.round(a.amount)} ${Math.round(a.amount) === 1 ? 'صنف' : 'أصناف'}${a.detail ? ` (${a.detail}${a.amount > 3 ? '…' : ''})` : ''}`
  if (a.type === 'SessionOverTime') return `جلسة ${a.detail ?? ''} تجاوزت وقتها بـ ${Math.round(a.amount)} دقيقة`.replace('جلسة  ', 'جلسة ')
  if (a.type === 'CancelledDrinksWaiting') return `${a.detail ?? ''} مشروب من جلسات ملغية لم يُحاسب بقيمة ${money(a.amount)}`
  return `${ALERT_AR[a.type] ?? 'تنبيه'}${a.staffName ? ` · ${a.staffName}` : ''}`
}

/** Outage notices stay unread until acknowledged explicitly on the sessions page. */
export const isPersistentAlert = (a: { type: string }) => a.type === 'OutageAutoClosed' || a.type === 'OutageReviewPending'
export function alertHref(a: { type: string; entityId: string }): string {
  if (a.type === 'OutageAutoClosed') return `/admin/sessions#outage-${encodeURIComponent(a.entityId)}`
  if (a.type === 'OutageReviewPending') return '/admin/sessions#outage-notices'
  return ALERT_ROUTE[a.type] ?? '/admin/audit-logs'
}
