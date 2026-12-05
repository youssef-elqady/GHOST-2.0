import Script from 'next/script'
import type { Metadata, Viewport } from 'next'
import { ThemeProvider } from '@/components/theme-provider'
import { ConfirmProvider } from '@/components/confirm-dialog'
import { ToastProvider } from '@/components/toast'
import { OpeningSplash } from '@/components/opening-splash'
import { SPLASH_BOOTSTRAP } from '@/lib/opening-splash'
import './globals.css'

export const metadata: Metadata = {
  title: 'GHOST · إدارة وتشغيل المكان',
  description: 'نظام إدارة وتشغيل GHOST PlayStation.',
  generator: 'v0.app',
}

export const viewport: Viewport = {
  colorScheme: 'light dark',
  themeColor: '#0e0e0d',
  userScalable: true,
}

const themeBootstrap = `(function () {
  try {
    var saved = window.localStorage.getItem('ghost-theme');
    var theme = saved === 'light' || saved === 'dark'
      ? saved
      : (window.matchMedia('(prefers-color-scheme: dark)').matches ? 'dark' : 'light');
    document.documentElement.classList.toggle('dark', theme === 'dark');
  } catch (_) {
    document.documentElement.classList.add('dark');
  }
})();`

export default function RootLayout({ children }: Readonly<{ children: React.ReactNode }>) {
  return (
    <html lang="ar" dir="rtl" suppressHydrationWarning>
      <head>
        <Script id="ghost-theme-bootstrap" strategy="beforeInteractive">
          {themeBootstrap}
        </Script>
        {/* A plain inline script, not next/script: that one is queued for the app's JS bundle and would run after a slow PC
            has already painted the app. This one runs while the head is parsed, before the first paint. */}
        <script dangerouslySetInnerHTML={{ __html: SPLASH_BOOTSTRAP }} />
      </head>
      <body className="antialiased">
        <ThemeProvider><ConfirmProvider><ToastProvider>{children}</ToastProvider></ConfirmProvider></ThemeProvider>
        <OpeningSplash />
      </body>
    </html>
  )
}
