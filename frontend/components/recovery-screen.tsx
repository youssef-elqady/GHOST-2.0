'use client'
/* Full navigation deliberately bypasses a possibly broken client layout. */
/* eslint-disable @next/next/no-html-link-for-pages */

/** Rendering recovery only. No operation request is retried by this component. */
export function RecoveryScreen({ reset }: { reset: () => void }) {
  return <main className="recovery-screen" dir="rtl"><section><h1>تعذر عرض الصفحة</h1><p>يمكنك إعادة عرض الصفحة. هذا الزر لا يرسل عملية دفع ولا يكررها.</p><p>لو ظهر الخطأ أثناء الدفع، راجع سجل الفواتير قبل محاولة دفع جديدة.</p><button type="button" onClick={reset}>إعادة المحاولة</button><a href="/">العودة للرئيسية</a></section></main>
}
