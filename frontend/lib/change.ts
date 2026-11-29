/** Cash handed over versus what is due. Display only: nothing here is sent to the server or stored. */
export type ChangeResult = { kind: 'empty' } | { kind: 'short'; amount: number } | { kind: 'change'; amount: number }

export function changeFor(received: string, due: number): ChangeResult {
  const text = received.trim().replace(/[٠-٩]/g, (d) => String('٠١٢٣٤٥٦٧٨٩'.indexOf(d)))
  if (text === '') return { kind: 'empty' }
  const value = Number(text)
  if (!Number.isFinite(value) || value < 0) return { kind: 'empty' }
  const cents = Math.round(value * 100) - Math.round(due * 100)
  return cents < 0 ? { kind: 'short', amount: -cents / 100 } : { kind: 'change', amount: cents / 100 }
}
