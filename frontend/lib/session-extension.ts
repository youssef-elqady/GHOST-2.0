/*
 * Extra time on a session is a money figure: the server bills the minutes, so the screen must only send what the owner
 * allows - a whole number of minutes between 5 and 720 (reviewer #2, 4 Dec 2026). The input used to accept any digits,
 * so "0" or "99999" went to the server and only the server's own check stood between it and a wrong bill.
 */
export const MIN_EXTRA_MINUTES = 5
export const MAX_EXTRA_MINUTES = 720

/** The minutes to send, or null when the typed value is not a whole number in range. Arabic digits are accepted. */
export function validExtraMinutes(raw: string): number | null {
  const western = raw.trim().replace(/[٠-٩]/g, (d) => String('٠١٢٣٤٥٦٧٨٩'.indexOf(d)))
  if (!/^\d+$/.test(western)) return null
  const minutes = Number(western)
  if (!Number.isInteger(minutes) || minutes < MIN_EXTRA_MINUTES || minutes > MAX_EXTRA_MINUTES) return null
  return minutes
}
