# GHOST 2.0 — session and invoice lifecycle in the three hard cases, and shift handover with open work

**Design only. Nothing here is implemented.** Written 21 Dec 2026 for Youssef's approval, after his decisions of 04:32
(item 8) and the three lifecycle decisions plus the handover block he gave next.

**Where the code stands right now:** item 8 (session time) is implemented on `fix/item8-session-timing-a87adce`, draft
PR #47 into `land/dec15`. That is the stopping point: no further behaviour until he has seen this design. No migration,
no data change, no merge.

## His decisions on this design (21 Dec 2026, recorded as his words)

These are binding on the design and on any implementation; nothing below is a suggestion where one of them applies.

1. **A session that finds no valid shift stays pending for settlement.** It is never recorded against an arbitrary shift.
2. **Handover is complete and atomic, never partial.**
3. **Debt collected after a handover is recorded on the collecting shift, with the original shift preserved.**
4. **Use `RowVersion` to protect concurrent updates**, unless there is a documented technical reason that a better
alternative is required; that reason must come to him before anything is chosen.
5. **Exactly one notification per pending operation, with duplicates prevented.**
6. **An outage under five seconds needs no Admin alert, but a proven outage is still excluded from play time.**
7. **The Admin may record a manual outage, with the reason, the time, the user's identity and an audit entry.**
8. **Before proposing any UPS model, show its USB compatibility with the venue machine.**
9. **The shift on which a pending session is settled is chosen explicitly by the Admin for every single operation.**
10. **The pending-session notification disappears when settlement succeeds and the invoice is created, even if that
invoice is on account. The debt itself stays in the debt ledger.**
11. **The restart gap is option 3.** In his worked example the player is billed 56 minutes and 56 EGP, and the four
excluded minutes are recorded as an explicit exception for the Admin.

Two corrections he made to the design, which the body now follows:
- **Three shift references, never one column with two meanings.** `StartShiftId` (where the session started),
  `ReceivedByShiftId` (the shift that accepted it at a handover) and `InvoicedOnShiftId` (the shift the invoice is issued
  on, and the shift the money belongs to). `EndShiftId` keeps one meaning only — the shift whose cashier closed the
  session — and no rule in this design reads it as the invoicing shift. The earlier text used `EndShiftId` for both and
  that conflict is gone.
- **A clean restart is not billed by default.** Whether the player pays for a restart gap is his decision, and section 1
  shows the invoice effect on a worked example instead of assuming an answer.

---

## الخلاصة (للقراءة السريعة)

1. **انقطاع الكهرباء:** مش هنستنتج السبب من النبضة. هنعتمد على دليل حقيقي إن الكهربا قطعت (يو بي إس بيعرف يقول
   "شغال على البطارية" و"رجع التيار"). لو فيه دليل: وقت الانقطاع بيتشال من وقت اللعب مهما كان قصير، واللاعب مبيتسرّبش
   عليه. لو مفيش دليل: الوقت مش بيتشال تلقائي، الجلسة بتروح للمراجعة عند الأدمن، والقرار له.
2. **جلسة محددة بوقت خلص وقتها ومفيش شيفت مفتوح:** الجلسة بتتقفل على الوقت بالظبط، الجهاز بيتفضى، وفاتورة ناقصة أو
   على شيفت عشوائي ممنوعة. بتبقى "مستحقة التحصيل" (Pending) والأدمن هو اللي بيحسمها، والوقت والمبلغ مجمّدين مش
   بيعاد حسابهم.
3. **شيفت الإغلاق التلقائي:** الجلسة بتتقفل على الشيفت اللي بدأت عليه. لو الشيفت ده مقفول أو غير صالح، الحالة بتروح
   للأدمن — مش بتتحمّل على كاشير تاني.
4. **التسليم بين الكاشيرين:** الكاشير الجديد يفتح شيفته ويستلم العمليات المفتوحة، وبعدها القديم يقفل شيفته. الجلسات
   بتكمل بنفس وقت بدايتها، والطلبات والمشروبات بتتنقل بنفس التفاصيل، والمخزون مبيتخصمش مرتين، والفاتورة والفلوس بعد
   التسليم على الشيفت الجديد، وكل حاجة بتحتفظ بالشيفت الأصلي والشيفت اللي استلم.
5. **الأسئلة المفتوحة** في آخر المستند، ومحتاجة قراره قبل أي كود.
6. **قراراته اللي اتاخدت في 21 ديسمبر** مسجلة في أول المستند بنص كلامه: الجلسة اللي مفيش لها شيفت صالح تفضل معلقة
   ومبتتحطش على شيفت عشوائي، التسليم كامل وذري (مش جزء جزء)، الدين اللي بيتحصل بعد التسليم بيتسجل على الشيفت اللي
   حصّل مع الاحتفاظ بالأصلي، الحماية من التعارض بـ `RowVersion`، إشعار واحد بس لكل عملية معلقة، انقطاع أقل من 5 ثواني
   من غير تنبيه بس برضه بيتشال من وقت اللعب، الأدمن يقدر يسجل انقطاع يدوي بالسبب والوقت وهويته وفي سجل التدقيق، ومفيش
   اقتراح موديل UPS قبل ما يتأكد توافقه مع USB على جهاز المكان.
7. **الشيفتات بقت تلاتة منفصلين:** الشيفت اللي بدأت عليه الجلسة، والشيفت اللي استلمها في التسليم، والشيفت اللي
   اتصدرت عليه الفاتورة. عمود واحد مبيتحملش أكتر من معنى، واللبس اللي كان في النص القديم اتشال.
8. **وقت إعادة التشغيل:** مش مفروض إنه على اللاعب. المستند بيعرض الفرق على مثال محسوب (60 جنيه في الساعة: 60 جنيه لو
   الوقت ده على اللاعب، 56 لو اتشال) والقرار قراره.
9. **الشيفت اللي بتتحصل عليه الجلسة المعلقة** بيختاره الأدمن لكل عملية بنفسه، والإشعار بيختفي لما التحصيل ينجح
   والفاتورة تتعمل — حتى لو على الحساب — والدين بيفضل في سجل الديون.
10. **وقت إعادة التشغيل (قراره):** الخيار التالت. في المثال بتاعه اللاعب بيدفع 56 دقيقة و56 جنيه، والدقايق الأربعة
    المستبعدة بتتسجل استثناء صريح للأدمن في سجل الفجوات — بالبداية والنهاية والمدة والسبب ومصدر الدليل، ومن غير تكرار،
    ولو التوقيت مش موثوق الحالة بتروح للمراجعة بدل ما الوقت يتخصم على أساس مش مؤكد. والفجوة مش مصروف ومش حركة خزنة
    ومبتظهرش في أي دفتر فلوس.

---

## 0. What the code does today (the starting point)

Facts read from `a87adce` + the item 8 branch, so the design argues from the code, not from memory.

| Area | Today |
| --- | --- |
| Session states | `Active` → `Completed` or `Cancelled`; `NeedsReview` freezes an outage session until an Admin acts; `StartShiftId`, `EndShiftId`. |
| Billing | Per segment: `(end − start) − pause union`, ticks, rate captured at segment start; one `Round(…, 0, AwayFromZero)` on the session total. Nothing is stored per hour. |
| Invoices | A `Sale` row with `SessionId`, `ShiftId`, a live-invoice unique filtered index (one Paid/Pending per session); a refunded invoice is never rebilled. The session total is recomputed from the closed segments at checkout and stored as one whole-pound line. |
| Auto close at the limit | `AutoCloseTimedSessionsHandler`: due when the play-time limit is used up; needs `GetOpenShiftIdAsync()` (a `FirstOrDefault` over open shifts, no ordering); no open shift → the session stays `Active` indefinitely; it releases the device and audits. |
| Power cut | Heartbeat row updated every 30 s; at start-up a gap > 120 s is an outage: a closed pause is stored, the session closes at the last saved moment (`CloseAfterOutage`), one `SaveChanges` for everything. Under 120 s nothing is detected and the downtime is billed. |
| Handover | Does not exist. A shift cannot be closed with an active session on it; there is no way to pass open work to the next cashier. |

Three consequences worth naming, because the design has to remove them:
- An auto-close lands on whichever open shift the database happened to return first.
- A session at its limit with no open shift keeps running and keeps billing past the limit it was sold.
- A power cut is inferred from the heartbeat alone, so a real 40-second cut is billed to the player and a normal restart
  under two minutes is invisible.

---

## 1. Case 1 — a power cut is excluded only with evidence that the mains failed

### The rule he set
Exclude the outage from play time even when it is shorter than two minutes, **but only when it is established that the
power actually went out**. The player is never charged for the outage. If the machine stopped without that evidence, do
not silently exclude the time: record it for review. Never decide the cause from the heartbeat alone.

### Where the evidence comes from
A small USB UPS that reports its own state (APC Back-UPS / Eaton 5E class, HID power device). Two facts matter and both
are readable on Windows without vendor software:
- **on battery** (mains lost), and
- **on mains** (mains back).

A tiny local agent (a Windows service or a scheduled task next to the API) polls that state every second and posts
transitions to the API on loopback with a shared secret:

```
POST /api/system/power    { "at": "2026-12-21T18:04:11.220Z", "state": "MainsLost" | "MainsRestored",
                            "source": "UpsAgent", "machine": "<machine name>" }
```

The API appends to a new table `PowerEvents` (append-only, never updated or deleted):

| Column | Meaning |
| --- | --- |
| `Id` | |
| `At` | When the transition happened, on the venue clock |
| `Kind` | `MainsLost`, `MainsRestored`, `CleanStop`, `Started` |
| `Source` | `UpsAgent`, `Manual` (an Admin says "the power went at 18:04"), `None` |
| `MachineName`, `RecordedAt` | Provenance |

`CleanStop` / `Started` come from the API itself (graceful shutdown, start-up) and exist to tell a restart apart from a
crash: a restart with the power on writes `CleanStop` before it dies, so its gap is never mistaken for an outage.

### Three stops, three different answers

His list separates a power cut, a restart and a crash. They are told apart by two pieces of evidence only: what the
UPS says about the mains, and whether the app wrote `CleanStop` on its way down.

| Case | Evidence | Play time | Admin |
| --- | --- | --- | --- |
| **Restart** (shutdown or reboot with the power on) | `CleanStop` written inside the gap, UPS says mains never left | The gap is **excluded** from play time and recorded as an explicit exception in the gap log; in the worked example 56 of 60 minutes are billed | Sees every exception in the gap log; nothing to do unless the timing is untrustworthy |
| **Crash** (the app or Windows died, power on) | No `CleanStop`, UPS says mains never left | The gap is **not billed and not silently excluded**: the session goes to `NeedsReview` with the bill frozen at the last heartbeat | Settles it: accept the end time or set the real one |
| **Power cut** | `MainsLost` inside the gap (with `MainsRestored`, or the start, after it) | The window `[MainsLost, MainsRestored]` is excluded **exactly**, with no minimum duration; the session closes at the last heartbeat | After-the-fact notice only; no decision needed |

```
gap      = now − lastHeartbeat
evidence = the PowerEvents that overlap [lastHeartbeat − ε, now]
```

- A 40-second cut with `MainsLost` is an outage and is excluded. A 15-minute gap with no event is a crash and goes to
  review. The 120-second threshold no longer decides any of it; it only decides whether a stop is worth a notice.
- The player is never charged for a proven outage, however short.
- Nothing is excluded on the strength of the heartbeat alone, which is the rule he set.

### The restart gap — decided: option 3

A clean restart is not an outage: the power was on and the machine came back by itself. **He decided option 3 on 21 Dec
2026: the gap is excluded from play time and recorded as an explicit exception the Admin can see.** Worked example, at 60
EGP an hour:

| | Wall clock | Play billed | Invoice |
| --- | --- | --- | --- |
| The session runs | 18:00 → 19:00 | | |
| Clean restart, app back | 18:20 → 18:24 (4 min) | | |
| **Decided: the gap is excluded, and logged** | 60 min | 56 min | **56 EGP**, and one exception row: 18:20 → 18:24, 4 minutes, reason "clean restart", evidence "CleanStop" |

The four minutes are not free money and they are not a discount: they were never play time. The venue gives them up and
the Admin can see every one of them, so a restart that took time off a bill is never invisible.

### The gap log: one row per gap, with the evidence that proves it

A new append-only table `SessionGapLog`, one row per excluded gap:

| Column | Meaning |
| --- | --- |
| `Id` | |
| `SessionId`, `SessionSegmentId` | What the gap was taken off |
| `From`, `To`, `Duration` | The gap itself, on the venue clock |
| `Kind` | `Restart`, `Crash`, `PowerCut` |
| `Reason` | Why it was excluded, in the same vocabulary as the case |
| `EvidenceSource` | `UpsAgent`, `CleanStop`, `Manual` (with the Admin's id and reason), or `None` |
| `EvidenceEventId` | The `PowerEvents` row (or the `CleanStop` row) that proves it |
| `RecordedAt`, `RecordedByUserId` | Provenance |

**Duplicate recording is prevented by the database**: a unique index on `(SessionSegmentId, From, To)` (or an
`OperationKey` of the same three values) means the same gap cannot be logged twice, however many recovery passes replay
it. The row is written in the same transaction as the closed pause and the session close, so a gap can never be logged
without being excluded, or excluded without being logged.

**If the timing is not trustworthy, nothing is deducted.** "Not trustworthy" means any of: no evidence event for the
window; a gap whose start or end falls outside the session's own segment; two overlapping gaps that disagree; an
`EvidenceEventId` that belongs to a different machine; or a manual entry without the Admin's id and reason. In all of
those the session goes to `NeedsReview` with the bill frozen at the last heartbeat and the Admin decides — an uncertain
basis never removes time from a bill on its own.

**The gap is not money.** It never becomes an expense, a discount, a write-off, a treasury movement or a drawer
adjustment, and it appears in no money ledger or revenue total. The only places it exists are the session's own history,
the gap log, and the Admin's view of it. A report may count gap minutes as "time not played"; it may never convert them
to pounds.

### The window between the last heartbeat and the power coming back

The session's play time stops at the **last heartbeat**: the last moment the app can prove the machine was running. The
session is closed at that instant, so nothing after it is billed — the device being unavailable is handled by the
session ending, not by a pause that has to be trusted.

On top of that, a proven outage is stored as a closed pause over `[MainsLost, MainsRestored]`. Billing is
`segment end − segment start − union(pauses)`, and every pause is **clipped to the segment**. The two mechanisms cannot
double-count:

- If `MainsLost` is before the last heartbeat (the PC ran on battery while the console was already dead), the pause
  covers `[MainsLost, last heartbeat]` and is clipped at the segment end; the part after the heartbeat falls outside the
  segment and is never subtracted twice.
- If the last heartbeat is before `MainsLost`, the session has already ended there; the later event belongs to no
  session and is ignored for billing.
- If the app came back before the mains did, the machine was on battery: the session is closed at the last heartbeat, a
  new session cannot start on a device that is still held, and the pause is replayed idempotently (the same window twice
  is one pause row).
- The player is never charged for time the device was unavailable: the session ends at the last heartbeat, and the
  battery window before it is a pause.
- Nothing is excluded twice: one session, one segment, one clipped union. A test asserts the bill of an outage session
equals the bill of a session that simply ended at the last heartbeat.

The 120-second threshold stops being a verdict and becomes a report filter: the heartbeat says *when* we stopped, only
the power evidence says *why*. A 40-second cut with a `MainsLost` event is an outage and is excluded; a 15-minute gap
with no event is not.

### What the Admin sees
One row per unexplained stop in the existing bell and the existing outage page: device, session, last saved moment, the
amount as it stands, and two buttons — "set the real end time" and "accept as it is". Both are audited. The amount is
never recalculated by the system afterwards.

### Tests
- A proven 40-second cut: play time excludes 40 s, the bill matches a session that never stopped.
- A proven cut longer than two minutes: same, nothing double-deducted (the pause union already guarantees it).
- A restart with `CleanStop`: the gap is excluded, the invoice is 56 EGP in the worked example, exactly one gap-log row
exists with its start, end, duration, reason and evidence source, and a replayed recording creates no second row.
- A gap whose timing is not trustworthy (no evidence, outside the segment, two overlapping gaps, another machine, a manual
  entry without an Admin id): `NeedsReview`, nothing deducted, the Admin decides.
- The gap is not money: after a restart, the shift's expenses, treasury movements and revenue totals are identical to the
  same session with no gap.
- A crash with no evidence: `NeedsReview`, bill frozen at the last heartbeat, the Admin's decision is what closes it.
- Evidence arriving late (the agent posts after the API recovered): the window is still applied, once, idempotently
  (the same window posted twice is one pause — `AddClosedPause` already dedupes).
- The UPS never reports (unplugged/absent): behave as "no evidence", never as "outage".

### Decided (his words, 21 Dec 2026)
- **An outage under five seconds needs no Admin alert, but a proven outage is still excluded from play time.** So the
  five-second floor is a notice filter, never a billing filter: a 3-second proven cut is excluded and silent.
- **The Admin may record a manual outage, with the reason, the time, the user's identity and an audit entry.** That is
  `PowerEvents` with `Source = Manual`, plus `Reason`, `RecordedByUserId` and an audit row naming the Admin.
- **Before proposing any UPS model, show its USB compatibility with the venue machine.** No model is proposed in this
  document; the proposal will come with the machine's USB/HID report, the driver situation and a test that the state is
  readable without vendor software.

---

## 2. Case 2 — a timed session at its limit with no open shift

### The rule he set
It must not stay open forever. It ends at the limit, but an incomplete invoice or one attached to a random shift is
forbidden. If the invoice cannot be recorded, keep a pending state the Admin can settle, with no recalculation of time.

### Design

**Closing is unconditional.** The instant the play-time limit is used up, the session closes:
- `Status = Completed`, `EndedAt = the exact instant the limit ran out` (already computed today from the running
  intervals, so a pause cannot move it after the fact),
- the device is released, so the room can be sold again,
- `EndShiftId = session.StartShiftId` — the closing shift, and the only thing `EndShiftId` means; `InvoicedOnShiftId`
  stays null until an invoice exists,
- an audit row: `Session.ClosedAtTimeLimit` with the frozen `billableSeconds` and `amount`.

Nothing here depends on a shift being open. A closed venue and an open one produce the same end and the same figures.

**Two settlement paths, decided by the start shift's state at that moment:**

| Start shift | What happens |
| --- | --- |
| Open | The session appears in the normal uninvoiced list of that shift. A cashier bills it with the ordinary checkout (a session-only invoice). |
| Closed, or not valid | The session becomes **pending settlement**: it appears in a new Admin queue with its frozen figures, and no cashier can invoice it. The Admin settles it. |

**Pending settlement is a derived state, not a new lifecycle state**: `Completed` + closed by the system + no live
invoice. That means no migration and no risk of a stuck flag; the queue is a query. (If he prefers an explicit flag and
a timestamp, that is one nullable column in a later migration — a presentation choice, not a billing one.)
**One notification per pending operation, prevented by the database** (his decision, 21 Dec 2026): a notification row
carries a deterministic key built from the operation — `pending-settlement:{sessionId}` — and a **unique filtered index
on `(Kind, OperationKey) WHERE ResolvedAt IS NULL`**. The sweep inserts with that key; a second attempt violates the
index and is swallowed as "already notified". The protection is the constraint, not the sweep's logic: two sweeps, two
processes or a retried request cannot produce a second row. The row is resolved (`ResolvedAt` set) when settlement
succeeds and the invoice is created, **even when that invoice is on account**; the debt itself stays in the debt ledger.

**"No recalculation of time".** The invoice is built from the closed segments, which are immutable once ended: the same
`GetTotalBillableDuration` and the same single rounding produce the same pound forever. To make that visible and
auditable, the invoice line will carry the frozen `billableSeconds` next to the amount (today the receipt recomputes the
duration; item 8 already makes it print the billed play time, and this adds the number the invoice was made from).

**"No incomplete invoice".** An invoice is created either complete — every line, a total that equals its lines, a
number from the sequence — or not at all. Pending settlement is not a half-built invoice; it is a session waiting for
one.

### Settling a pending session: the Admin chooses the shift, every time
- **The settling shift is chosen explicitly by the Admin for every single operation** (his decision, 21 Dec 2026). The
design never infers it and never defaults it.
- The invoice is recorded on that shift: `Sale.ShiftId = InvoicedOnShiftId = the shift the Admin chose`, which is where
  the cash lands.
- The session keeps `StartShiftId` untouched, so the report still says which shift sold the time, and the audit row says
  "settled by Admin, session from shift X, invoiced on shift Y, reason".
- `ReceivedByShiftId`, when a handover happened, stays as it was: the three references are independent and none of them
  is overwritten by settlement.

The alternative — amending a closed shift's totals — is forbidden by the closed-invoice/shift immutability rule, so it is
not offered.

### Tests
1. **No shift at all**: the session closes at the limit, the device is free, no invoice exists, it appears in the Admin
   queue with the exact amount, and settling it later produces the same amount.
2. **The start shift is closed**: same as above; no cashier of another shift can invoice it; the Admin can.
3. **More than one open shift** (data that already exists): the close uses `StartShiftId`, so the answer does not depend
   on which shift the query returns. A test with two open shifts proves the figure is identical either way.
4. **Repeated automatic close**: a second sweep (and a third) changes nothing — no second end, no second audit amount,
   no second invoice.
5. **The race between recovery and the automatic close**: both paths, run in either order, produce one end and one
   amount (the startup gate already orders them; the test proves the money is the same if the order is reversed).
6. **Exactly once**: for each of the above, a query proves `count(live invoices for the session) ≤ 1`, and that the sum
   of invoiced amounts equals the sum of closed sessions' amounts in the period.

---

## 3. Case 3 — which shift an automatic close belongs to

**Rule:** the `ShiftId` the session was started on. If that shift is closed or invalid, the case goes to the Admin; it is
never loaded onto another cashier.

**Design:**
- Both system closes (`AutoCloseTimedSessionsHandler`, `PowerOutageHandler`) set `EndShiftId = session.StartShiftId` and
  never touch `InvoicedOnShiftId`. `GetOpenShiftIdAsync()` is removed from both paths, so no ordering question can exist.
- The device is always released and the time always frozen at the true end.
- If the start shift is not open, the session is pending settlement (case 2), not a cashier's problem.
- The three references are separate and never overwritten: `StartShiftId` (sold the time), `ReceivedByShiftId`
  (accepted it at a handover), `InvoicedOnShiftId` (the invoice's shift). `EndShiftId` records only which shift's cashier
  closed the session, and no report or rule reads it as the invoicing shift.
- One guard stays: an Admin may close a shift with a pending session on it (otherwise the venue could never close), and
  the pending session survives the shift close — it is a session-level state, not a shift-level one.

**Tests:** the five listed in case 2 already cover it; add one that an Admin can close the start shift while a pending
session exists, and the pending session is still there afterwards.

---

## 4. Shift handover with open work

### His rules, restated as invariants
1. The new cashier opens his shift and accepts the open operations.
2. Only after acceptance can the old cashier close his own shift.
3. Sessions keep running on their original start time and never restart their timer.
4. Drinks and uninvoiced orders move to the new shift with the same details and quantities.
5. Stock is never deducted a second time because of the handover.
6. Invoices and money collected after the handover belong to the new shift. **Debt collected after a handover is
   recorded on the collecting shift, with the original shift preserved** (his decision, 21 Dec 2026): the collection row
   carries both explicitly — `OriginalShiftId` (the shift the debt was created on) and `CollectedOnShiftId` (the shift
   that took the cash) — plus the cashier, the time and the amount, and the drawer counts the cash on the collecting
   shift only. Neither id is derived at read time; both are written with the collection.
7. Every session and order keeps a record of the original shift and the shift that received it and issued the invoice:
   `StartShiftId` (original, never overwritten), `ReceivedByShiftId` (the shift that accepted it) and
   `InvoicedOnShiftId` (the shift the invoice was issued on). No single column carries two of those meanings.
8. The old shift cannot be closed while open operations exist that no new shift has accepted, so responsibility is never
   lost.

### Model (one migration, when approved)
- `ShiftHandovers`: `Id, FromShiftId, ToShiftId, OfferedAt, OfferedByUserId, AcceptedAt, AcceptedByUserId, Status
  (Offered | Accepted | Cancelled)`.
- `ShiftHandoverItems`: `Id, HandoverId, Kind (Session | UninvoicedOrder | PendingSettlement), EntityId, Note`. The list
  the new cashier accepts is materialised so "what was accepted" is provable later.
- On `Session`: `ReceivedByShiftId` (nullable) and `InvoicedOnShiftId` (nullable). `StartShiftId` stays the original;
  `EndShiftId` keeps its one meaning (which shift's cashier closed it).
- On an uninvoiced `Sale`: `ReceivedByShiftId` (nullable). An issued invoice never moves.
- `ShiftOperationLog` rows (audit): offered, accepted, item moved, shift closed after handover.

### Flow
1. Old cashier: "hand over" → the API lists open operations (running sessions started on his shift, session items not
   yet billed, pending settlements whose start shift is his) and creates a `ShiftHandovers` row (`Offered`).
2. New cashier opens his shift → sees "open operations waiting to be accepted" with the list, the devices, the play time
   so far and the drinks → **accepts all of them**. Acceptance is complete and atomic, never partial (his decision, 21 Dec
   2026): the handover is one transaction, and either every listed operation moves or none does.
3. On acceptance, in one transaction: sessions get `ReceivedByShiftId = newShift` (timer untouched: `StartShiftId`,
   segment starts and pauses are not modified), uninvoiced orders get `ReceivedByShiftId = newShift`, the handover row
   becomes `Accepted`, audit rows are written. **No stock movement is created** — nothing was sold twice; the items
   already deducted stock when they were added.
4. Old cashier closes his shift. The close guard checks: no session on this shift is `Active` **unless** it has been
   received by a shift that accepted it; no uninvoiced order without a receiver; no pending settlement without an
   acceptance. If any exist, the close is refused with the list and the reason.
5. Invoicing after the handover: a session received by shift B is invoiced on shift B — `InvoicedOnShiftId = B`, and
   `Sale.ShiftId = B` — while `StartShiftId` (A) and `ReceivedByShiftId` (B) stay as they are, so the invoice, the session
   and the handover each name the shift they mean. Money and cash land on B, which is his rule 6.

### Why the timer cannot restart, and why stock cannot double
- The timer is a function of segment start/pause timestamps; handover writes none of them. A test asserts the billable
  time and the amount before and after acceptance are identical to the second.
- Stock is deducted when a session item is added (`StockMovement` rows with their own ids). A handover only changes which
  shift owns the item; a test asserts the number of `StockMovement` rows for the session is unchanged and the product's
  quantity is unchanged.

### Tests he asked for
1. Handover with one running session: accepted, the old shift closes, the timer and amount are unchanged to the second.
2. Handover with several sessions across several devices: all move, each keeps its own start time.
3. Handover with drinks and uninvoiced orders: the items move with the same product, quantity and prices; the invoice
   after the handover lands on the new shift.
4. The timer continues and no second stock deduction: counts of `StockMovement` and product quantities identical before
   and after.
5. Closing the old shift before the new one accepts is refused, and the message names what is still open.
6. A proven power cut versus a restart with the power on (case 1's tests reused inside a handover scenario: the outage
   window is excluded, the restart gap follows his decision on the worked example, and neither changes the handover's
   figures).
8. **Debt collection across a handover**: a debt created on shift A and collected on shift B writes one collection row
   with `OriginalShiftId = A` and `CollectedOnShiftId = B`; the drawer counts the cash on B only, the debt ledger still
   shows A as where it started, and a report test proves the day's collected cash and the outstanding ledger both add up
   with no amount counted twice and none lost.
7. No duplicated invoice or collection: after a handover, one session yields exactly one live invoice, and the day's
   revenue is the same as if the handover had never happened (a test that runs the same session twice, once with a
   handover and once without, and compares the money).

---

## 5. Exactly-once billing — the invariants the tests will pin

1. **One end per session**: only an `Active` session can be closed; a second close throws; the sweep catches and skips.
2. **One live invoice per session**: the existing unique filtered index; a refunded invoice is never rebilled.
3. **The invoice is derived from closed segments only**: no path writes an amount into a session and re-reads it.
4. **Concurrency**: `RowVersion` on `Session`, as he decided on 21 Dec 2026 (a migration, applied only after his
   approval of this design). Two writers that loaded the same `Active` session then collide on save instead of silently
   overwriting each other; the loser re-reads and sees the session already settled. This replaces the conditional-update
   alternative, and no other alternative is proposed.
5. **Settlement cannot be lost**: a completed session without a live invoice always appears in exactly one queue (the
   start shift's list when it is open, the Admin's when it is not), and both queues are queries over the same rows, so a
   row cannot be in neither.
6. **One live notification per operation**: a unique filtered index on `(Kind, OperationKey) WHERE ResolvedAt IS NULL`,
   with a deterministic key such as `pending-settlement:{sessionId}`. A duplicate insert fails at the database, not in the
   sweep's logic; the row resolves when settlement succeeds and the invoice exists, on account or paid.
7. **One gap, one log row**: a unique index on `(SessionSegmentId, From, To)`, written in the same transaction as the
   exclusion, so a replayed recovery can neither exclude twice nor log twice.
8. **An unbilled gap is never money**: no expense, no discount, no write-off, no treasury movement, no drawer
   adjustment, no revenue line. It exists only as time, in the session's history and the gap log.

---

## 6. Decisions taken, and the little that still needs his word

**Taken by him on 21 Dec 2026** (recorded at the top of this document in his words): a session with no valid shift stays
pending and is never put on an arbitrary shift; handover is complete and atomic; debt collected after a handover is
recorded on the collecting shift with the original preserved; `RowVersion` protects concurrent updates; exactly one
notification per pending operation; an outage under five seconds is silent but still excluded; the Admin may record a
manual outage with reason, time, identity and an audit entry; no UPS model before its USB compatibility with the venue
machine is shown; **the settling shift is chosen explicitly by the Admin for every single operation**; and **the pending
notification disappears when settlement succeeds and the invoice is created, even when that invoice is on account, while
the debt itself stays in the debt ledger**. The three shift references are separated (`StartShiftId`, `ReceivedByShiftId`,
`InvoicedOnShiftId`) and `EndShiftId` carries one meaning only.

**Still open, and only these:**
1. **The UPS**: the model proposal comes with the machine's USB/HID evidence, the driver situation and a test that the
   state is readable without vendor software. Until a UPS is in place, every stop is "no evidence" and goes to review —
   safe, but it puts work on the Admin.
2. **The five-second notice floor** is his, but its exact wording on the Admin page is not: does a silent 3-second proven
   cut leave any trace at all (a line in the session's history and the gap log) or nothing?

---

## 7. What is not in this design

- No change to prices, discounts, rounding, or the time source.
- No change to the closed-invoice immutability rule.
- No migration applied, no data touched, no merge.
- Item 8 (session time) is the only behaviour already committed, on its own branch, and it stops there.

---

## 8. Coverage against his required list

Every item he named, and where it is answered. "Committed" means it is in item 8 on the branch and green in CI;
"designed" means it needs his approval before code.

| # | His requirement | Where | State |
| --- | --- | --- | --- |
| 1 | A power cut, a restart and a computer crash as separate cases | Section 1 (the three-row table) | Designed; the pieces that exist today (heartbeat, closed pause, review flag, auto-close) are reused |
| 2 | Paused time excluded from the invoice, the notifications and the reports | Section 9 (the table of every path that prices time) | Invoice and reports **committed**; the outage notice **committed**; the Admin over-time alert was already on play time |
| 3 | A timed session reaching its limit when no shift is open | Section 2 | Designed; today it stays open (committed behaviour does not change it) |
| 4 | Handover of a shift with sessions running and orders unbilled to the next shift | Section 4 | Designed |
| 5 | Preserving the original shift and recording the receiving shift | Section 4 (`StartShiftId` original, `ReceivedByShiftId` the receiver, `InvoicedOnShiftId` the invoice's shift; `EndShiftId` no longer carries the invoicing meaning; handover items materialised) | Designed |
| 6 | Recovery after an interruption without a duplicate close or a duplicate invoice | Section 10 (the matrix) | Partly **committed** (one end per session, one live invoice per session, the startup gate); the concurrency guard needs his choice |
| 7 | The race between recovery and automatic close | Section 10 and section 2 test 5 | **Committed**: `OutageRecoveryGate` (bounded 30 s) plus `CloseAfterOutage` capping at the session's own limit, so either order gives one end and one amount; the test is on the branch |

---

## 9. Where paused time must be excluded: invoice, notifications, reports

Every place in the code that turns a session into time or money, and what it uses. "Pauses loaded" means the query
includes `Segments.ThenInclude(Pauses)`; without it the pause union is empty and the time is overstated.

| Path | What it produces | Today | After item 8 |
| --- | --- | --- | --- |
| Checkout / the invoice's gaming line (`SaleHandler` → `SessionRepository.GetByIdAsync`) | The amount charged | Pauses loaded | Correct |
| The invoice's printed play time (`SaleGamingQueries`) | The duration on the receipt | Pauses loaded, but fell back to the wall clock when the billable figure was under a second | **Fixed**: prints the billed play time, nothing else |
| The staff screen, its countdown, the five-minute warning, the end-of-time siren | The live figure and the alerts | The screen subtracted pauses without unioning or clipping, and the warning and siren followed the wall clock | **Fixed**: the screen uses the server's union, clipped, and the alerts follow the limit |
| The Admin's outage notice (`PowerOutageHandler.ListNoticesAsync` → `OutageRepository.ListUnacknowledgedAsync`) | The amount and seconds on the notice | Pauses **not** loaded: a paused session was reported as if every minute had been played | **Fixed** |
| The Admin's outage review list (`ListNeedingReviewAsync`) | The amount if ended at the outage start | Pauses loaded | Correct |
| The over-time alert (`AlertQueries` 11b) | Minutes past the limit | Play time | Correct, and now consistent with the new limit |
| The paused-too-long alert (`AlertQueries` 7b) | Minutes paused | Pause rows directly | Correct |
| The device report (`ReportQueries.GetDeviceReportAsync`) | Hours and revenue per device | Pauses **not** loaded | **Fixed** |
| The period's played hours (`ReportQueries.ComputeGamingHoursAsync`) | Hours in the period | Pauses **not** loaded | **Fixed** |
| Cancelled-session played time (`ReportQueries.GetSessionCancellationsAsync`) | Time given away | Pauses **not** loaded | **Fixed** |
| Every other report | Money | Read from recorded invoices, never recomputed from sessions | Correct by construction |

One rule to keep: a report may sum recorded invoice rows freely, but a report that recomputes time from a session must
load its pauses. A test per row above, on SQL Server, is part of item 8's work.

---

## 10. Recovery without a duplicate close or a duplicate invoice

The state machine that makes this provable, and the tests that prove it.

**Invariants**
1. Only an `Active` session can be closed; `CloseAtTimeLimit` and `CloseAfterOutage` both throw otherwise, and every
   caller treats that as "already settled".
2. The end is always the same instant whichever path closes it: the limit for a timed close, the last saved moment (or
   the limit, if earlier) for an outage close.
3. A session has at most one live invoice (the existing unique filtered index) and a refunded invoice is never rebilled.
4. The invoice is derived from the closed segments, so a second settlement attempt cannot produce a second amount.
5. Exactly one queue owns an uninvoiced completed session: the start shift's list when it is open, the Admin's
   pending-settlement list when it is not. Both are queries over the same rows, so a session cannot be in neither and
   cannot be billed twice from two places.
6. The two automatic paths (recovery, timed sweep) are serialised at start-up by `OutageRecoveryGate`.

**Test matrix**

| Scenario | Expected |
| --- | --- |
| Recovery then sweep, same session | One close, at the outage end; one amount |
| Sweep then recovery, same session | Same close, same amount (the gate makes this order unreachable, the cap makes it harmless) |
| Two sweeps in a row | The second closes nothing, writes no audit amount, creates no invoice |
| Recovery replayed (the same window again) | The same pause row, not a second one |
| Checkout racing the close | One live invoice; if the close wins, the checkout sees a closed session and bills the same figure |
| Admin settles a pending session twice | One invoice; the second attempt is refused by the live-invoice index |
| A session with a refunded invoice | Never rebilled; the Admin sees the refunded invoice |

**Concurrency, decided:** `RowVersion` on `Session`, as he chose. Two writers that loaded the same `Active` session
collide on save instead of overwriting; the loser re-reads and finds the session settled. The tests above are written to
pass with it.
