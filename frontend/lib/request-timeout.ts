/*
 * Every call to the API gets a deadline (reviewer #2, 4 Dec 2026). Without one a request can hang forever with the cashier
 * looking at a frozen screen, and the honest question ("did the sale go through?") is never asked.
 *
 * The two kinds of call need different endings:
 *  - a read that times out changed nothing, so it says so plainly and can simply be retried;
 *  - a write that times out may or may not have been committed. It must never be retried blindly: the screen has to say
 *    the result is unknown and send the cashier to the invoice log first.
 */
export const READ_TIMEOUT_MS = 15_000
export const WRITE_TIMEOUT_MS = 20_000

let readMs = READ_TIMEOUT_MS
let writeMs = WRITE_TIMEOUT_MS

/** Tests shorten the deadline; nothing in the app calls this. */
export function configureRequestTimeouts(next: { readMs?: number; writeMs?: number }): void {
  if (typeof next.readMs === 'number') readMs = next.readMs
  if (typeof next.writeMs === 'number') writeMs = next.writeMs
}

/** A write is anything that is not a read: a POST, a PUT, a PATCH, a DELETE. */
export function isWrite(init?: { method?: string }): boolean {
  const method = (init?.method ?? 'GET').toUpperCase()
  return method !== 'GET' && method !== 'HEAD'
}

/**
 * A compute-only POST writes nothing (a quote), so a timeout must end like a read: retry it. Callers say so explicitly.
 */
export function timeoutFor(init?: { method?: string }, readOnly = false): number {
  return !readOnly && isWrite(init) ? writeMs : readMs
}

export const READ_TIMEOUT_MESSAGE = 'لم يرد النظام في الوقت المحدد. لم يتغيّر شيء، ويمكنك المحاولة مرة أخرى.'
export const WRITE_UNKNOWN_MESSAGE =
  'لم يرد النظام في الوقت المحدد، ولا نعرف هل تمت العملية أم لا. راجع سجل الفواتير أولًا؛ لا تُعد الإرسال قبل أن تتأكد، حتى لا تتكرر الفاتورة.'

/** The result of a write is unknown: it may have been committed. Never retried automatically. */
export class UnknownResultError extends Error {
  readonly resultUnknown = true
  constructor(message: string = WRITE_UNKNOWN_MESSAGE) {
    super(message)
    this.name = 'UnknownResultError'
  }
}

/** The ending a timed-out call gets, by kind. */
export function timeoutError(init?: { method?: string }, readOnly = false): Error {
  return !readOnly && isWrite(init) ? new UnknownResultError() : new Error(READ_TIMEOUT_MESSAGE)
}

/** A fetch that hit its deadline (or was aborted) rather than failing to connect. */
export function isDeadlineError(reason: unknown): boolean {
  return reason instanceof Error && (reason.name === 'AbortError' || reason.name === 'TimeoutError')
}
