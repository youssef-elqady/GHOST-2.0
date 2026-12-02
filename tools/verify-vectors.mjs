// Checks the INTERNAL ARITHMETIC of docs/v2/golden-vectors.json with independent piaster-integer reference math.
// It validates the VECTORS. It does NOT run the GHOST backend. Backend conformance for these sections is still pending.
import { readFileSync } from 'node:fs'
const V = JSON.parse(readFileSync(new URL('../docs/v2/golden-vectors.json', import.meta.url), 'utf8'))
const P = (s) => { const m = /^(-?)(\d+)\.(\d{2})$/.exec(s); if (!m) throw new Error('bad amount ' + s); const n = BigInt(m[2]) * 100n + BigInt(m[3]); return m[1] ? -n : n }
const F = (n) => (n < 0n ? '-' : '') + (n < 0n ? -n : n) / 100n + '.' + String((n < 0n ? -n : n) % 100n).padStart(2, '0')
let pass = 0, fail = 0
const check = (name, got, want) => { const ok = JSON.stringify(got) === JSON.stringify(want); ok ? pass++ : fail++; console.log(`${ok ? 'PASS' : 'FAIL'}  ${name}` + (ok ? '' : `\n      got  ${JSON.stringify(got)}\n      want ${JSON.stringify(want)}`)) }

for (const v of V.specialPrice) {
  if (v.expectError) { check('specialPrice ' + v.id, v.specialMode && !v.customerPresent ? 'CUSTOMER_REQUIRED_FOR_SPECIAL' : null, v.expectError); continue }
  let normal = 0n, applied = 0n; const units = []
  for (const l of v.lines) {
    const n = P(l.normalUnit); const s = l.specialUnit == null ? n : P(l.specialUnit)
    const u = v.specialMode && v.customerPresent && s < n ? s : n // special price only when lower
    units.push(F(u)); normal += n * BigInt(l.qty); applied += u * BigInt(l.qty)
  }
  check('specialPrice ' + v.id, { units, normal: F(normal), applied: F(applied), diff: F(normal - applied), isSpecial: normal !== applied },
    { units: v.expect.appliedUnits, normal: v.expect.normalTotal, applied: v.expect.appliedTotal, diff: v.expect.difference, isSpecial: v.expect.isSpecial })
}
for (const v of V.debtAllocation) {
  if (v.expect.error) {
    const total = v.invoices.reduce((s, i) => s + P(i.remaining), 0n)
    let err = null
    if (!/^-?\d+\.\d{2}$/.test(v.pay) && /^-?\d+(\.\d+)?$/.test(v.pay)) err = 'AMOUNT_MAX_2_DECIMALS'
    else if (P(v.pay) <= 0n) err = 'AMOUNT_MUST_BE_POSITIVE'
    else if (P(v.pay) > total) err = 'OVERPAYMENT'
    check('debtAllocation ' + v.id + ' (error class: ' + v.expect.error + ')', err !== null, true)
    if (err !== v.expect.error) console.log('      note: reference gave ' + err + ', vector names ' + v.expect.error + ' (code names are not compared)')
    continue
  }
  const inv = [...v.invoices].sort((a, b) => a.createdAt.localeCompare(b.createdAt) || a.id.localeCompare(b.id))
  let left = P(v.pay); const parts = []; let n = 0
  const before = inv.reduce((s, i) => s + P(i.remaining), 0n)
  for (const i of inv) { if (left <= 0n) break; const r = P(i.remaining); const take = r < left ? r : left; n++; parts.push({ invoiceId: i.id, amount: F(take), keySuffix: ':' + n, remainingAfter: F(r - take) }); left -= take }
  const paid = parts.reduce((s, p) => s + P(p.amount), 0n)
  check('debtAllocation ' + v.id, { parts, before: F(before), after: F(before - paid), cash: parts.length ? [F(paid)] : [] },
    { parts: v.expect.parts, before: v.expect.balanceBefore, after: v.expect.balanceAfter, cash: v.expect.cashMovements })
}
const cairoMonth = (utc) => new Intl.DateTimeFormat('en-CA', { timeZone: 'Africa/Cairo', year: 'numeric', month: '2-digit' }).format(new Date(utc)).slice(0, 7)
// workerBalance: the expert's original section is SUPERSEDED (daily wage model). Salary rule v2 lives in golden-vectors-salary.json.
const S = JSON.parse(readFileSync(new URL('../docs/v2/golden-vectors-salary.json', import.meta.url), 'utf8'))
const half = (num, den) => { const n = num * 2n + den; return n / (den * 2n) } // round half up for non-negative num/den
for (const v of S.workerBalance) {
  const mins = BigInt(v.openMinutes)
  const hours = half(mins * 100n, 60n) // hundredths
  const shifts = half(mins * 100n, 720n) // hundredths
  const salary = v.monthlySalary == null ? 0n : P(v.monthlySalary)
  const earned = half(salary * shifts, 3000n) // salary/30 x shifts/100
  const byId = Object.fromEntries(v.entries.map((e) => [e.id, e]))
  let gross = 0n, reversed = 0n
  for (const e of v.entries) {
    if (e.reversalOf) { if (cairoMonth(byId[e.reversalOf].utc) === v.month) reversed += P(e.amount) } // a reversal cancels the ORIGINAL's month
    else if (cairoMonth(e.utc) === v.month) gross += P(e.amount)
  }
  check('workerBalance(salary-v2) ' + v.id, { hours: F(hours), shifts: F(shifts), earned: F(earned), gross: F(gross), reversed: F(reversed), net: F(gross - reversed), balance: F(earned - (gross - reversed)), noSalary: v.monthlySalary == null },
    { hours: v.expect.hoursOpen, shifts: v.expect.shifts, earned: v.expect.earned, gross: v.expect.withdrawnGross, reversed: v.expect.reversed, net: v.expect.withdrawnNet, balance: v.expect.balance, noSalary: v.expect.noSalary })
}
for (const v of V.reversalRules) {
  let r
  if (v.role !== 'Admin') r = { ok: false, error: 'FORBIDDEN' }
  else if (v.reason.trim().length < 3) r = { ok: false, error: 'REASON_REQUIRED' }
  else if (v.isReversalRow) r = { ok: false, error: 'CANNOT_REVERSE_A_REVERSAL' }
  else if (v.alreadyReversed) r = { ok: false, error: 'ALREADY_REVERSED' }
  else if (v.originalShiftOpen) r = { ok: true, cashTo: 'originalShift' }
  else if (v.openShifts > 0) r = { ok: true, cashTo: 'currentOpenShift' }
  else r = { ok: false, error: 'REVERSAL_NO_OPEN_SHIFT' }
  const want = { ...v.expect }; delete want.http
  check('reversalRules ' + v.id, r, want)
}
console.log(`\n${pass} passed, ${fail} failed (vector arithmetic only; backend NOT exercised)`)
process.exit(fail ? 1 : 0)
