/**
 * The drawer, as the run's own movements make it.
 *
 * The acceptance run moves money in a fixed order, and every movement is recorded as it happens with the shift it
 * belongs to and a reference of its own. This file turns that list into the balance after each movement and the figure
 * the drawer must hold at close. It is arithmetic, not evidence: what it proves is that the scenario adds up and that no
 * movement is counted twice. What the drawer really held is the API's and the database's word, and the close step
 * compares the three.
 *
 * Two refusals matter as much as the sum:
 *  - a movement that would take the drawer below zero is refused here, because a scenario that pays more than the drawer
 *    holds is not a scenario the venue can run, and a negative "expected" would silently hide it;
 *  - the same reference twice is refused, because a movement recorded twice is a figure counted twice - the exact
 *    double-count this stage is about.
 */
import { readFileSync } from 'node:fs'

export type Kind = 'in' | 'out'

/** One cash movement of the run: what it was, which shift it belongs to, and the reference that makes it unique. */
export type Movement = {
  kind: Kind
  amount: number
  what: string
  ref: string
  shiftId: string
}

export type Step = Movement & { before: number; after: number }

export type Ledger = { opening: number; steps: Step[]; expected: number; totalIn: number; totalOut: number }

const piasters = (value: number) => Math.abs(value * 100 - Math.round(value * 100)) <= 1e-6

/**
 * Walk the movements against the opening cash. Every refusal names the movement, so a failure in the acceptance run
 * says which line of the scenario was wrong rather than only that the total did not match.
 */
export function drawerLedger(opening: number, movements: Movement[]): Ledger {
  if (!Number.isFinite(opening)) throw new Error(`the opening cash is not a number: ${String(opening)}`)
  if (!piasters(opening)) throw new Error(`the opening cash is not whole piasters: ${opening}`)
  const seen = new Set<string>()
  let balance = Math.round(opening * 100) / 100
  let totalIn = 0
  let totalOut = 0
  const steps: Step[] = []
  for (const movement of movements) {
    if (movement.ref.trim() === '') throw new Error(`${movement.what}: a movement with no reference cannot be matched to anything`)
    if (movement.shiftId.trim() === '') throw new Error(`${movement.what} (${movement.ref}): a movement with no shift is not a drawer movement`)
    if (seen.has(movement.ref)) throw new Error(`${movement.what} (${movement.ref}): this movement is already in the ledger - counted twice`)
    if (!Number.isFinite(movement.amount) || movement.amount <= 0) throw new Error(`${movement.what} (${movement.ref}): the amount must be a positive number, got ${movement.amount}`)
    if (!piasters(movement.amount)) throw new Error(`${movement.what} (${movement.ref}): ${movement.amount} is not whole piasters`)
    const before = balance
    const after = Math.round((movement.kind === 'in' ? balance + movement.amount : balance - movement.amount) * 100) / 100
    if (after < 0) {
      throw new Error(`${movement.what} (${movement.ref}): ${movement.amount} leaves the drawer at ${after} - more than it holds (${before})`)
    }
    seen.add(movement.ref)
    if (movement.kind === 'in') totalIn += movement.amount
    else totalOut += movement.amount
    steps.push({ ...movement, before, after })
    balance = after
  }
  return { opening: Math.round(opening * 100) / 100, steps, expected: balance, totalIn: Math.round(totalIn * 100) / 100, totalOut: Math.round(totalOut * 100) / 100 }
}

/**
 * Read the movements file the run wrote. A missing file is refused: an absent file is not an empty drawer, and reading
 * it as one would let a run that never recorded anything close against a number nobody produced.
 */
export function readMovements(path: string): Movement[] {
  let text: string
  try {
    text = readFileSync(path, 'utf8')
  } catch {
    throw new Error(`the movements file is missing (${path}) - the drawer cannot be computed from a file that was never written`)
  }
  return text
    .split('\n')
    .filter((line) => line.trim() !== '')
    .map((line, index) => {
      let parsed: unknown
      try {
        parsed = JSON.parse(line)
      } catch {
        throw new Error(`movements line ${index + 1}: not JSON`)
      }
      const m = parsed as Partial<Movement>
      if (typeof m.kind !== 'string' || (m.kind !== 'in' && m.kind !== 'out')) throw new Error(`movements line ${index + 1}: kind must be in or out`)
      if (typeof m.amount !== 'number') throw new Error(`movements line ${index + 1}: amount must be a number`)
      if (typeof m.what !== 'string') throw new Error(`movements line ${index + 1}: what must be a string`)
      if (typeof m.ref !== 'string') throw new Error(`movements line ${index + 1}: ref must be a string`)
      if (typeof m.shiftId !== 'string') throw new Error(`movements line ${index + 1}: shiftId must be a string`)
      return { kind: m.kind, amount: m.amount, what: m.what, ref: m.ref, shiftId: m.shiftId } as Movement
    })
}

/** A table of the balance before and after each movement, for the report and for a failure message. */
export function renderLedger(ledger: Ledger): string {
  const lines = [`opening ${ledger.opening.toFixed(2)}`]
  for (const step of ledger.steps) {
    lines.push(`${step.kind === 'in' ? '+' : '-'}${step.amount.toFixed(2)}  ${step.after.toFixed(2)}  ${step.what}  [${step.ref}]`)
  }
  lines.push(`expected ${ledger.expected.toFixed(2)} (in ${ledger.totalIn.toFixed(2)} / out ${ledger.totalOut.toFixed(2)})`)
  return lines.join('\n')
}
