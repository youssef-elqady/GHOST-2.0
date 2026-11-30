'use client'
/* Full navigation deliberately bypasses a possibly broken client layout. */
/* eslint-disable @next/next/no-html-link-for-pages */
export default function GlobalError({ reset }: { error: Error & { digest?: string }; reset: () => void }) {
  return <html lang="ar" dir="rtl"><body style={{ margin: 0, background: '#101a24', color: '#edf3f6', fontFamily: 'Arial, sans-serif' }}><main style={{ maxWidth: 560, margin: '15vh auto', padding: 24 }}><h1>تعذر فتح النظام</h1><p>أعد عرض الصفحة. إعادة المحاولة هنا لا تكرر أي عملية دفع.</p><p>لو توقف العرض أثناء الدفع، راجع سجل الفواتير قبل دفع جديد.</p><button type="button" onClick={reset}>إعادة المحاولة</button><p><a style={{ color: '#9bd8b7' }} href="/">العودة للرئيسية</a></p></main></body></html>
}
