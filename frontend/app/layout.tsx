import type { Metadata, Viewport } from 'next'
import { ThemeProvider } from '@/components/theme-provider'
import { ConfirmProvider } from '@/components/confirm-dialog'
import { ToastProvider } from '@/components/toast'
import { OpeningSplash } from '@/components/opening-splash'
import { SPLASH_BOOTSTRAP } from '@/lib/opening-splash'
import { THEME_BOOTSTRAP } from '@/lib/theme-bootstrap'
// Tokens first: every spacing, radius, type and control size comes from here.
import './tokens.css'
import './globals.css'

export const metadata: Metadata = {
  title: 'GHOST · إدارة وتشغيل المكان',
  description: 'نظام إدارة وتشغيل GHOST PlayStation.',
}

// The browser chrome follows the app's own theme, not the operating system: light is the default
// (owner, 5 Dec 2026) and ThemeProvider rewrites this value when the user switches to dark.
export const viewport: Viewport = {
  colorScheme: 'light dark',
  themeColor: '#f5f5f3',
  userScalable: true,
}

export default function RootLayout({ children }: Readonly<{ children: React.ReactNode }>) {
  return (
    <html lang="ar" dir="rtl" suppressHydrationWarning>
      <head>
        {/* Both head scripts are plain inline scripts, not next/script: that is queued for the app's JS bundle and would run
            after a slow PC has already painted. They run while the head is parsed, before the first paint. */}
        <script dangerouslySetInnerHTML={{ __html: THEME_BOOTSTRAP }} />
        <script dangerouslySetInnerHTML={{ __html: SPLASH_BOOTSTRAP }} />
      </head>
      <body className="antialiased">
        <ThemeProvider><ConfirmProvider><ToastProvider>{children}</ToastProvider></ConfirmProvider></ThemeProvider>
        <OpeningSplash />
      </body>
    </html>
  )
}
