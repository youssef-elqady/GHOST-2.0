/** Arabic display labels for codes the server stores in English. Stored data is never changed; unknown codes show as-is. */
const AUDIT: Record<string, string> = {
  'Session.OutageAcknowledged': 'اطلاع على إغلاق جلسة بعد انقطاع', 'StaffTask.Created': 'مهمة جديدة', 'StaffTask.Done': 'إنجاز مهمة', 'StaffTask.Cancelled': 'إلغاء مهمة',
  'Device.Created': 'إضافة جهاز', 'Device.RatesChanged': 'تغيير أسعار جهاز', 'Device.Renamed': 'تغيير اسم جهاز', 'Device.Deactivated': 'إيقاف جهاز', 'Device.Reactivated': 'إرجاع جهاز', 'Device.Deleted': 'حذف جهاز', 'SupplierPayment.Recorded': 'تسجيل دفعة لمورد', 'Treasury.OwnerCollected': 'تحصيل من الخزنة', 'Customer.Updated': 'تعديل عميل', 'Customer.Deactivated': 'إخفاء عميل', 'Customer.Reactivated': 'إرجاع عميل', 'Worker.Renamed': 'تغيير اسم شخص', 'Product.Renamed': 'تغيير اسم منتج', 'Product.Deleted': 'حذف منتج', 'Product.PackSet': 'تعديل عبوة منتج', 'Product.PrepStepsSet': 'تعديل طريقة تحضير مشروب', 'Category.Hidden': 'إخفاء فئة', 'ManualDebt.Recorded': 'تسجيل دين', 'ManualDebt.Settled': 'تحصيل دين', 'ManualDebt.Reversed': 'إلغاء دين', 'ManualDebt.Hidden': 'إخفاء دين', 'Expense.Recorded': 'تسجيل مصروف', 'Expense.Reversed': 'عكس مصروف', 'AdminPayable.Settled': 'ردّ مستحق للأدمن', 'StaffConsumption.Recorded': 'تسجيل مسحوبات موظف', 'StaffConsumption.PersonRecorded': 'تسجيل سحوبات على اسم',
  'Debt.Created': 'تسجيل دين على عميل', 'Debt.PaymentRecorded': 'تسجيل سداد دين', 'Debt.StaffPaymentRecorded': 'تسجيل سداد دين (موظف)', 'Customer.Created': 'إضافة عميل', 'Sale.Checkout': 'إتمام بيع', 'StockReceipt.Create': 'تسجيل استلام مخزون', 'Category.Created': 'إضافة قسم', 'Category.Updated': 'تعديل قسم', 'Category.Deleted': 'حذف قسم', 'Category.ProductsMoved': 'نقل منتجات بين الأقسام', 'Ingredient.Created': 'إضافة خامة', 'Recipe.LineSet': 'ضبط مكوّن في وصفة', 'Recipe.LineRemoved': 'حذف مكوّن من وصفة', 'Recipe.Approved': 'اعتماد وصفة', 'Recipe.Drafted': 'إرجاع الوصفة لمسودة', 'Recipe.Cleared': 'مسح وصفة', 'SpecialPrice.ProductSet': 'ضبط سعر خاص لمنتج', 'SpecialPrice.RateSet': 'ضبط سعر خاص لجهاز', 'Worker.Created': 'إضافة عامل', 'Worker.WithdrawalRecorded': 'تسجيل سحب عامل', 'Worker.WithdrawalReversed': 'إلغاء سحب عامل', 'Worker.WageSet': 'ضبط مرتب عامل', 'Worker.DaysSet': 'ضبط أيام عمل عامل', 'Worker.DayRateSet': 'ضبط يومية عامل', 'Worker.AttendanceAnswered': 'تسجيل حضور عامل', 'Worker.AttendanceMoved': 'تعديل حضور عامل', 'Worker.DayRateCorrected': 'تصحيح يومية عامل', 'Worker.DayRateEnded': 'إنهاء يومية عامل', 'Worker.Deactivated': 'إيقاف عامل', 'Worker.Reactivated': 'إرجاع عامل',
  'Admin.Bootstrapped': 'تهيئة حساب المدير', 'Authentication.AccountLocked': 'إيقاف الحساب مؤقتًا', 'Authentication.LoginFailed': 'محاولة دخول فاشلة',
  'Authentication.LoginSucceeded': 'تسجيل دخول', 'Authentication.Logout': 'تسجيل خروج', 'Authentication.PasswordChangeDenied': 'رفض تغيير كلمة المرور',
  'Authentication.PasswordChangeFailed': 'فشل تغيير كلمة المرور', 'Authentication.PasswordChangeTokenIssued': 'طلب تغيير كلمة المرور', 'Authentication.PasswordChanged': 'تغيير كلمة المرور',
  'Authentication.RefreshFamilyRevoked': 'إنهاء جلسات الدخول', 'Authentication.RefreshRejected': 'رفض تجديد الدخول', 'Authentication.RefreshReplayDetected': 'محاولة إعادة استخدام دخول قديم', 'Authentication.RefreshBusy': 'تعارض مؤقت في تجديد الجلسة',
  'Authentication.RefreshSucceeded': 'تجديد الدخول', 'Authentication.SessionsRevoked': 'إنهاء كل جلسات الدخول', 'Authentication.LoginDenied': 'رفض تسجيل الدخول',
  'Authentication.LoginDenied.InactiveAccount': 'رفض الدخول: الحساب موقوف', 'Authentication.LoginDenied.LockedOut': 'رفض الدخول: الحساب مقفل مؤقتًا',
  'Backup.Created': 'نسخة احتياطية', 'Backup.ExternalCopyFailed': 'فشل نسخ النسخة الاحتياطية للخارج', 'Backup.Failed': 'فشل النسخ الاحتياطي', 'Backup.RehearsalSucceeded': 'اختبار استعادة ناجح', 'Backup.RehearsalFailed': 'اختبار استعادة فشل',
  'Product.BarcodeGenerated': 'إنشاء باركود', 'Product.Created': 'إضافة منتج', 'Product.Disabled': 'تعطيل منتج', 'Product.Enabled': 'تفعيل منتج', 'Product.ImageRemoved': 'حذف صورة منتج', 'Product.ImageSet': 'حفظ صورة منتج', 'Product.PriceSet': 'تغيير سعر منتج', 'Product.StaffPriceSet': 'تغيير سعر الستاف', 'Product.TrackStockEnabled': 'تفعيل تتبع مخزون منتج', 'Product.TrackStockDisabled': 'إيقاف تتبع مخزون منتج', 'Product.StockThresholdSet': 'ضبط حد تحذير المخزون',
  'Sale.RefundedByStaff': 'مرتجع من الكاشير', 'Sale.CheckoutRejected': 'رفض عملية بيع', 'Sale.InvoiceNumberUnused': 'رقم فاتورة غير مستخدم', 'Sale.Paid': 'فاتورة مدفوعة', 'Sale.PaidWithDiscount': 'فاتورة مدفوعة بخصم', 'Sale.Printed': 'طباعة فاتورة', 'Sale.RefundRejected': 'رفض استرجاع', 'Sale.Refunded': 'استرجاع فاتورة', 'Sale.Reprinted': 'إعادة طباعة فاتورة',
  'Session.Cancelled': 'إلغاء جلسة', 'Session.ClosedAtTimeLimit': 'إغلاق جلسة عند نهاية وقتها', 'Session.Completed': 'إنهاء جلسة', 'Session.ItemAdded': 'إضافة منتج لجلسة', 'Session.ItemRemoved': 'حذف منتج من جلسة', 'Session.CarriedDrinksCharged': 'تحصيل مشروبات جلسة ملغية', 'Session.OutageApprovalRejected': 'رفض مراجعة انقطاع', 'Session.OutageApproved': 'اعتماد مراجعة انقطاع',
  'Session.PlayTypeChanged': 'تغيير نوع الجلسة (لعب/فيلم)', 'Session.Paused': 'إيقاف جلسة مؤقتًا', 'Session.PowerOutageDetected': 'انقطاع كهرباء أثناء جلسة', 'Session.Resumed': 'استئناف جلسة', 'Session.Started': 'بدء جلسة', 'Session.TimeLimitCleared': 'تحويل الجلسة لمفتوحة بلا حد وقت', 'Session.TimeLimitExtended': 'زيادة وقت الجلسة', 'Session.Transferred': 'نقل جلسة لجهاز آخر', 'Session.Voided': 'إبطال جلسة',
  'Setting.Changed': 'تغيير إعداد', 'Shift.Closed': 'إغلاق شيفت', 'Shift.HandoverAcknowledged': 'استلام شيفت', 'Shift.HandoverDiscrepancy': 'فرق عند تسليم الشيفت', 'Shift.Opened': 'فتح شيفت',
  'Stock.AdjustRejected': 'رفض تعديل مخزون', 'Stock.Adjusted': 'تعديل مخزون', 'Stock.IntakeCorrected': 'تصحيح توريد', 'Stock.IntakeCorrectionRejected': 'رفض تصحيح توريد',
  'StockReceipt.Approved': 'اعتماد توريد', 'StockReceipt.Created': 'تسجيل توريد', 'StockReceipt.Rejected': 'رفض توريد',
  'Stocktake.Approved': 'اعتماد جرد', 'Stocktake.Counted': 'تسجيل عدّ الجرد', 'Stocktake.Rejected': 'رفض جرد', 'Stocktake.Started': 'بدء جرد', 'Stocktake.Submitted': 'إرسال الجرد للمراجعة',
  'System.PowerOutageDetected': 'اكتشاف انقطاع كهرباء', 'System.Seeded': 'تهيئة بيانات أولية', 'User.Activated': 'تفعيل مستخدم', 'User.Deactivated': 'إيقاف مستخدم', 'User.PasswordReset': 'إعادة تعيين كلمة مرور', 'User.StaffCreated': 'إضافة موظف', 'User.WelcomeNameChanged': 'تغيير اسم الترحيب',
}
const ENTITY: Record<string, string> = {
  Authentication: 'تسجيل الدخول', User: 'مستخدم', Sale: 'فاتورة', Session: 'جلسة', Shift: 'شيفت', Product: 'منتج', StockReceipt: 'توريد', Stocktake: 'جرد', Device: 'جهاز',
  Setting: 'إعداد', Backup: 'نسخة احتياطية', BusinessDay: 'يوم عمل', System: 'النظام', Supplier: 'مورد', CashTransaction: 'حركة نقدية', Stock: 'مخزون',
  StaffTask: 'مهمة', SystemSetting: 'إعداد', BackupRecord: 'نسخة احتياطية', SupplierPayment: 'دفعة مورد', Expense: 'مصروف', ExpenseEntry: 'مصروف', AdminPayable: 'مستحق للأدمن', StaffConsumption: 'مسحوبات موظف', CustomerDebt: 'دين عميل', TreasuryDraw: 'تحصيل من الخزنة', ManualDebt: 'دين', Worker: 'عامل',
}
const ROLE: Record<string, string> = { Admin: 'مدير', Staff: 'موظف', admin: 'مدير', staff: 'موظف' }
const CATEGORY: Record<string, string> = { PS: 'بلايستيشن', PS4: 'بلايستيشن 4', PS5: 'بلايستيشن 5', VIP: 'كبار الزوار', Room: 'غرفة', LOUNGE: 'صالة', Lounge: 'صالة', PC: 'كمبيوتر', Gaming: 'ألعاب', Xbox: 'إكس بوكس' }
const TIMEZONE: Record<string, string> = { 'Africa/Cairo': 'القاهرة (توقيت مصر)', UTC: 'التوقيت العالمي', Western: 'أرقام إنجليزية (123)', Arabic: 'أرقام عربية (١٢٣)' }

export const auditActionLabel = (action: string) => AUDIT[action] ?? AUDIT[action.split('.').slice(0, 2).join('.')] ?? action
export const entityTypeLabel = (type: string) => ENTITY[type] ?? type
export const roleLabelAr = (role: string) => ROLE[role] ?? role
export const timezoneLabel = (zone: string) => TIMEZONE[zone] ?? zone
/** Replaces known Latin words inside a category like "PS5 VIP Room"; names the owner typed in Arabic pass through untouched. */
export const categoryLabel = (category: string) => category.split(/\s+/).map((w) => CATEGORY[w] ?? w).join(' ')
export const ALL_AUDIT_KEYS = Object.keys(AUDIT)
const CASH_TYPE: Record<string, string> = { OpeningBalance: 'رصيد افتتاحي', SaleCash: 'بيع نقدي', Expense: 'مصروف', Withdrawal: 'سحب من الدرج', StockPurchase: 'شراء مخزون', StockPurchaseReversal: 'عكس شراء مخزون', HandoverOut: 'تسليم شيفت', HandoverIn: 'استلام شيفت', Refund: 'استرداد', Adjustment: 'تسوية', SupplierPayment: 'دفعة مورد', DebtPayment: 'سداد دين', OwnerCollection: 'تحصيل من الخزنة', AdminPayableRepayment: 'ردّ مستحق للأدمن' }
const CASH_DIRECTION: Record<string, string> = { In: 'داخل', Out: 'خارج' }
const CASH_CATEGORY: Record<string, string> = { Advance: 'سلفة', Other: 'أخرى', Debt: 'سداد دين', Refund: 'استرداد', Sale: 'بيع', StockPurchase: 'شراء مخزون', StockPurchaseReversal: 'عكس شراء مخزون', WorkerWithdrawal: 'سحب عامل', WorkerWithdrawalReversal: 'عكس سحب عامل' }
export const cashTypeLabel = (t: string) => CASH_TYPE[t] ?? t
export const cashDirectionLabel = (d: string) => CASH_DIRECTION[d] ?? d
export const cashCategoryLabel = (c: string | null | undefined) => (c ? (CASH_CATEGORY[c] ?? c) : '—')
export const AUDIT_ACTIONS = Object.keys(AUDIT).filter((k) => k.split('.').length === 2)
export const ENTITY_TYPES = Object.keys(ENTITY)
const ITEM: Record<string, string> = { 'Gaming session': 'وقت اللعب', 'Gaming': 'وقت اللعب' }
/** Invoice line text: the server names the gaming line in English. Products keep the name the owner typed. */
export const itemDescriptionLabel = (d: string) => ITEM[d] ?? d
export const actorLabel = (actorType: string) => (actorType === 'System' ? 'النظام' : actorType)

const MOVEMENT_AR: Record<string, string> = {
  Purchase: 'توريد', Sale: 'بيع', SaleReturn: 'مرتجع بيع', Waste: 'هالك', Expired: 'منتهي الصلاحية',
  RecipeConsumption: 'استهلاك مكونات', StocktakeAdjustment: 'تسوية جرد', ManualAdjustment: 'تسوية يدوية',
  PurchaseReversal: 'عكس توريد', IntakeCorrection: 'تصحيح توريد', StaffConsumption: 'استهلاك موظف', StaffConsumptionReversal: 'عكس استهلاك موظف',
}
export const stockMovementLabel = (type: string) => MOVEMENT_AR[type] ?? 'حركة مخزون'

/** Cash-entry reason: the server writes a few English phrases; invoice numbers and typed Arabic text pass through. */
// The cancellation reason is stored as the enum name; the screen shows Arabic, never ChangedMind (browser run, zz1).
export const sessionCancelReasonLabel = (r: string | null | undefined) => {
  if (!r) return '—'
  const map: Record<string, string> = {
    ChangedMind: 'العميل غيّر رأيه',
    WrongDevice: 'جهاز غلط',
    MovedSeat: 'نقل مكان',
    OperatorError: 'خطأ من العامل',
    Other: 'سبب آخر',
  }
  // A reason may arrive with its details after the enum name ("ChangedMind: ..."): map the prefix and keep the rest.
  const head = Object.keys(map).find((k) => r === k || r.startsWith(`${k}:`) || r.startsWith(`${k} `))
  return head ? map[head] + r.slice(head.length) : r
}

export const cashReasonLabel = (r: string | null | undefined) => {
  if (!r) return '—'
  if (r === 'Stock receipt') return 'إيصال مخزون'
  let m = /^Sale (.+)$/.exec(r)
  if (m) return `بيع ${m[1]}`
  m = /^Receipt rejected: (.*)$/.exec(r)
  if (m) return `رفض إيصال: ${m[1]}`
  m = /^Refund of (\S+): (.*)$/.exec(r)
  if (m) return `استرداد ${m[1]}: ${m[2]}`
  return r
}

const BACKUP_TYPE: Record<string, string> = { Manual: 'يدوية', Scheduled: 'مجدولة', ShiftClose: 'عند قفل الشيفت' }
const BACKUP_STATUS: Record<string, string> = { Succeeded: 'نجحت', Failed: 'فشلت' }
export const backupTypeLabel = (t: string) => BACKUP_TYPE[t] ?? t
export const backupStatusLabel = (s: string) => BACKUP_STATUS[s] ?? s

/**
 * The note column and the failure toast, in the admin's words. The server sends a code it can be matched on, then its own
 * English; the English is never shown. A permission failure names the permission, because that is the thing to fix.
 */
export function backupNoteLabel(note: string | null | undefined): string {
  if (!note) return ''
  const text = note.replace(/^Failed: /, '').replace(/^Backup failed: /, '')
  if (text.startsWith('BACKUP_PERMISSION:BACKUP DATABASE')) return 'النسخة مش بتتعمل: حساب GHOST على SQL Server مالوش صلاحية BACKUP DATABASE. الأدمن بتاع السيرفر يدّيه الصلاحية دي، وبعد كده جرّب تاني.'
  if (text.startsWith('BACKUP_PERMISSION:BACKUP LOG')) return 'نسخ سجل المعاملات مش شغال: الحساب مالوش صلاحية BACKUP LOG.'
  if (text.startsWith('BACKUP_PERMISSION:CREATE DATABASE')) return 'اختبار الاستعادة محتاج صلاحية إنشاء قاعدة بيانات: حساب GHOST على SQL Server مالوش صلاحية CREATE ANY DATABASE. دي الصلاحية الناقصة: أدمن السيرفر يشغّل GRANT CREATE ANY DATABASE TO [حساب GHOST] وبعد كده جرّب تاني.'
  if (text.startsWith('BACKUP_PERMISSION:RESTORE')) return 'الاستعادة محتاجة صلاحية RESTORE DATABASE للحساب اللي GHOST شغال بيه. الأدمن يدّي الصلاحية دي.'
  if (text.startsWith('BACKUP_FOLDER:')) return 'SQL Server مش قادر يكتب في مجلد النسخ الاحتياطي: صلاحية المجلد للحساب اللي السيرفر شغال بيه. اختار مجلد تاني أو صلّح الصلاحية.'
  if (text.startsWith('BACKUP_SPACE:')) return 'مفيش مساحة كفاية على الهارد: النسخة (وخصوصًا النسخة التجريبية في اختبار الاستعادة) بتاخد مساحة قد حجم قاعدة البيانات. فضّي مساحة على الهارد اللي عليه SQL Server وجرّب تاني.'
  if (text.startsWith('BACKUP_FILE:')) return 'الملف ده مش نسخة سليمة: تالف أو ناقص أو مش نسخة GHOST. اعمل نسخة جديدة قبل ما تعتمد عليه.'
  if (text.startsWith('RESTORE_TARGET:')) return 'اختبار الاستعادة ما اتمش: ' + text.slice('RESTORE_TARGET:'.length).trim()
  if (text === 'COPIED') return 'اتعملت نسخة خارجية على الهارد التاني.'
  if (text.startsWith('SAME_VOLUME:')) return 'النسخة الخارجية على نفس الهارد بتاع مجلد النسخ، فمش هتحميك لو الهارد باظ. وصّل هارد تاني واختاره.'
  return text
}
