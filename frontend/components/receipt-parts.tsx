'use client'

import { GhostMarkReceipt } from '@/components/ghost-mark-receipt'

/**
 * The printed slip's shared pieces.
 *
 * The real invoice and the test slip printed from Admin -> Settings must look identical, because the owner picks a print
 * profile by comparing them. They used to be two hand-kept copies of the same markup, so a design change could land in
 * one and not the other. These pieces are that markup in one place; the two slips now differ only in their data.
 *
 * Everything here is black on white with no gray, no shadow and no image: a 203 dpi thermal head prints black or it
 * prints nothing, so the whole design is built from solid black, hairlines, dotted rules and type weight.
 */

/** The masthead: the ghost knocked out of a solid black band, with the wordmark and «جوست», and the ghost's wavy hem. */
export function ReceiptHead({ markSize = 50 }: { markSize?: number }) {
  return <>
    <header className="invoice-head">
      <span className="invoice-lockup">
        <span className="invoice-mark" aria-hidden="true"><GhostMarkReceipt size={markSize} tone="reverse" /></span>
        <span className="invoice-head-name">
          <strong>GHOST</strong>
          <span className="invoice-ar">جوست</span>
        </span>
      </span>
    </header>
    <svg className="invoice-hem" viewBox="0 0 240 8" preserveAspectRatio="none" aria-hidden="true" focusable="false">
      <path d="M0 0h240v4.4Q230 8 220 4.4T200 4.4T180 4.4T160 4.4T140 4.4T120 4.4T100 4.4T80 4.4T60 4.4T40 4.4T20 4.4T0 4.4Z" />
    </svg>
  </>
}

/** The invoice number line: the number is the biggest thing after the masthead, because it is what a customer quotes. */
export function ReceiptId({ number, badges }: { number: string; badges?: (string | false)[] }) {
  const shown = (badges ?? []).filter(Boolean) as string[]
  return <div className="invoice-id">
    <span>فاتورة</span>
    <b dir="ltr">{number}</b>
    {shown.length > 0 && <span className="invoice-badges">{shown.map((b) => <em key={b}>{b}</em>)}</span>}
  </div>
}

/** One label-to-figure line with a dotted leader, the way a paper ledger joins a name to its number. */
export function ReceiptRow({ k, v, strong = false }: { k: string; v: string; strong?: boolean }) {
  return <div className={strong ? 'invoice-row strong' : 'invoice-row'}>
    <span>{k}</span>
    <i className="invoice-lead" aria-hidden="true" />
    <b>{v}</b>
  </div>
}

/** A titled block: a black square, the title, and a hairline running to the edge. */
export function ReceiptBlock({ title, children, testId }: { title: string; children: React.ReactNode; testId?: string }) {
  return <div className="invoice-block" data-testid={testId}>
    <h3>{title}</h3>
    {children}
  </div>
}

/** The amount due: the only reversed block below the masthead, so the eye lands on it last and hardest. */
export function ReceiptDue({ amount, testId = 'invoice-total' }: { amount: string; testId?: string }) {
  return <div className="invoice-due"><span>المطلوب</span><b data-testid={testId}>{amount}</b></div>
}

/** The closing lines. The words are fixed by the owner; only their place on the paper is design. */
export function ReceiptFoot() {
  return <footer className="invoice-foot">
    <strong>شكرًا لاختياركم GHOST</strong>
    <span>نسعد بخدمتكم دائمًا</span>
  </footer>
}
