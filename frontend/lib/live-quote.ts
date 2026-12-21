export type LiveQuoteScope = { load: false } | { load: true; sessionId: string; shiftId: string }

/**
 * Whether the running session's live total is fetched at all (components/staff-pos.tsx:261, suppression 5 of 7,
 * 21 Dec 2026). With no running session, or with no open shift, there is nothing to quote: the panel shows the session's
 * own products total and no request is made, and the previous session's quote and its error banner are cleared.
 *
 * The numbers shown are always the server's own quote for that session, never a figure computed on the screen.
 */
export function liveQuoteScope(runningId: string | null, shiftId: string | null): LiveQuoteScope {
  if (!runningId || !shiftId) return { load: false }
  return { load: true, sessionId: runningId, shiftId }
}
