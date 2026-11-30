'use client'

/** React renders diagnostic text literally, never as HTML. Collapsed until requested. */
export function ErrorDetails({ text }: { text?: string }) {
  if (!text) return null
  return <details className="error-details"><summary>تفاصيل</summary><pre dir="auto">{text}</pre></details>
}
