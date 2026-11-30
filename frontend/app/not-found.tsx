import Link from 'next/link'
export default function NotFound() {
  return <main className="recovery-screen" dir="rtl"><section><h1>الصفحة غير موجودة</h1><p>قد يكون الرابط غير صحيح، أو نُقلت الصفحة.</p><Link href="/">العودة للرئيسية</Link></section></main>
}
