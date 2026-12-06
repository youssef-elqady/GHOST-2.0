/**
 * Every screen the QA expansion walks, in one place, so the inventory, the control audit, the state matrix, the role
 * checks and the screenshots all describe the same set. The order is the sidebar order the owner sees.
 *
 * The staff application is one route ("/") with ten sections inside it, so a staff "screen" is a section, not a path.
 * Detail routes (/admin/sales/<id> and friends) are not listed: they need a record id that only exists after a click,
 * so the control audit reaches them the way a person does, by pressing the row.
 */
export type Screen = { id: string; area: 'admin' | 'staff'; route: string; name: string }

export const ADMIN_SCREENS: Screen[] = [
  { id: 'admin:overview', area: 'admin', route: '/admin', name: 'نظرة عامة' },
  { id: 'admin:analytics', area: 'admin', route: '/admin/analytics', name: 'التحليلات' },
  { id: 'admin:sessions', area: 'admin', route: '/admin/sessions', name: 'الجلسات' },
  { id: 'admin:devices', area: 'admin', route: '/admin/devices', name: 'الأجهزة' },
  { id: 'admin:products', area: 'admin', route: '/admin/products', name: 'المنتجات' },
  { id: 'admin:inventory', area: 'admin', route: '/admin/inventory', name: 'المخزون' },
  { id: 'admin:catalog', area: 'admin', route: '/admin/catalog', name: 'الأقسام والخامات' },
  { id: 'admin:ingredients', area: 'admin', route: '/admin/ingredients', name: 'الخامات' },
  { id: 'admin:suppliers', area: 'admin', route: '/admin/suppliers', name: 'الموردون' },
  { id: 'admin:sales', area: 'admin', route: '/admin/sales', name: 'المبيعات والفواتير' },
  { id: 'admin:debts', area: 'admin', route: '/admin/debts', name: 'الديون' },
  { id: 'admin:special-prices', area: 'admin', route: '/admin/special-prices', name: 'الأسعار الخاصة' },
  { id: 'admin:workers', area: 'admin', route: '/admin/workers', name: 'العاملون والمسحوبات' },
  { id: 'admin:employees', area: 'admin', route: '/admin/employees', name: 'الموظفون' },
  { id: 'admin:shifts', area: 'admin', route: '/admin/shifts', name: 'الشيفتات' },
  { id: 'admin:cash-reconciliation', area: 'admin', route: '/admin/cash-reconciliation', name: 'مطابقة الخزينة' },
  { id: 'admin:collections', area: 'admin', route: '/admin/collections', name: 'التحصيل' },
  { id: 'admin:attendance', area: 'admin', route: '/admin/attendance', name: 'الحضور وساعات العمل' },
  { id: 'admin:tasks', area: 'admin', route: '/admin/tasks', name: 'المهام' },
  { id: 'admin:profit', area: 'admin', route: '/admin/profit', name: 'الأرباح' },
  { id: 'admin:expenses', area: 'admin', route: '/admin/expenses', name: 'المصروفات' },
  { id: 'admin:reports', area: 'admin', route: '/admin/reports', name: 'التقارير' },
  { id: 'admin:audit-logs', area: 'admin', route: '/admin/audit-logs', name: 'سجل التدقيق' },
  { id: 'admin:users-roles', area: 'admin', route: '/admin/users-roles', name: 'المستخدمون والصلاحيات' },
  { id: 'admin:settings', area: 'admin', route: '/admin/settings', name: 'الإعدادات' },
]

/** The staff sidebar, in the order staff-dashboard.tsx builds it. */
export const STAFF_SECTIONS = [
  'الرئيسية',
  'الأجهزة والجلسات',
  'الطلبات والمنتجات',
  'توريد المخزون',
  'الفواتير والمدفوعات',
  'الديون',
  'مسحوبات العاملين',
  'مشروباتي',
  'شيفتي',
  'سجل نشاطي',
]

export const STAFF_SCREENS: Screen[] = STAFF_SECTIONS.map((name) => ({
  id: 'staff:' + name,
  area: 'staff' as const,
  route: '/',
  name,
}))

export const ALL_SCREENS: Screen[] = [...ADMIN_SCREENS, ...STAFF_SCREENS]

/**
 * Labels whose press changes or destroys data. The control audit does not press these: it records them as skipped and
 * says so, because "pressing everything" on a screen that can close a shift or refund an invoice is not an audit, it is
 * a wrecking ball. Everything else on the screen is pressed and its effect observed.
 */
export const DESTRUCTIVE = /حذف|إغلاق الشيفت|تسجيل الخروج|خروج|مرتجع|استرداد|إلغاء الجلسة|تراجع|تصفير|إعادة تعيين|إيقاف/

/** A press that leaves the page (print, export, download) is an effect too, but it must not be left running. */
export const LEAVES_PAGE = /طباعة|تصدير|تنزيل|تحميل ملف/
