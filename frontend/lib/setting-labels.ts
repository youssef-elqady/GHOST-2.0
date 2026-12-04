/**
 * Arabic names for the server settings. The keys are the only ones the server accepts (SettingsCatalog on the backend),
 * and a setting the server sends without a name here would show its English key on the counter screen, so
 * `settingLabel` never returns the raw key to the screen and a test checks every catalog key has a name.
 */
export const SETTING_LABELS: Record<string, [string, string]> = {

  'Sessions:CancelWindowSeconds': ['مهلة إلغاء الجلسة', 'عدد الثواني بعد بدء الجلسة التي يستطيع فيها الموظف إلغاءها دون المدير.'],
  'Alerts:WithdrawalAmount': ['تنبيه السحب', 'تنبيه عندما يساوي سحب واحد هذا المبلغ أو أكثر.'],
  'Alerts:CashShortageAmount': ['تنبيه عجز الخزينة', 'يظهر تنبيه لأي عجز عند إغلاق الشيفت، ويصبح عاجلًا عندما يبلغ العجز ثلاثة أضعاف هذا المبلغ.'],
  'Alerts:PausedSessionMinutes': ['تنبيه الإيقاف المؤقت', 'تنبيه عندما تبقى جلسة موقوفة مؤقتًا هذا العدد من الدقائق أو أكثر، ويصبح عاجلًا عند ثلاثة أضعافه.'],
  'Alerts:DiscountPercent': ['تنبيه الخصم', 'تنبيه عندما يبلغ خصم الفاتورة هذه النسبة من إجماليها أو أكثر.'],
  'Alerts:CancellationsPerShift': ['تنبيه الإلغاءات', 'تنبيه عندما يلغي شيفت واحد هذا العدد من الجلسات أو أكثر.'],
  'Alerts:StocktakeLossValue': ['تنبيه خسارة الجرد', 'تنبيه عندما يخسر جرد معتمد هذه القيمة بسعر التكلفة أو أكثر.'],
  'Sales:MaxProductDiscountPercent': ['أقصى خصم على المنتجات (%)', 'أكبر خصم مسموح على منتجات الفاتورة. المدير دائمًا، والموظف كمان لو فعّلت له الخصم.'],
  'Sales:MaxGamingDiscountPercent': ['أقصى خصم على وقت اللعب (%)', 'أكبر خصم مسموح على وقت اللعب في الفاتورة. المدير دائمًا، والموظف كمان لو فعّلت له الخصم.'],
  'Sales:AllowZeroTotalInvoice': ['السماح بفاتورة إجماليها صفر', '1 يسمح للمدير بخصم الفاتورة حتى يصبح إجماليها صفرًا. 0 (الافتراضي) يمنع ذلك.'],
  'Sales:AllowStaffDiscount': ['السماح للموظف بالخصم', '1 يظهر للموظف خصم في الكاشير بحد أقصى نفس حدود المدير. 0 (الافتراضي) يجعل الخصم للمدير فقط.'],
}

/** [Arabic name, one-line Arabic explanation] for a setting key. Unknown keys get a neutral Arabic name, never the raw key. */
export function settingLabel(key: string): [string, string] {
  const known = SETTING_LABELS[key]
  if (known) return known
  return ['إعداد', 'إعداد من الخادم بدون شرح عربي بعد. راجع المسؤول.']
}

/** True when the text has at least one Arabic letter, used by the tests to keep names Arabic. */
export function hasArabic(text: string): boolean {
  return /[\u0600-\u06FF]/.test(text)
}
