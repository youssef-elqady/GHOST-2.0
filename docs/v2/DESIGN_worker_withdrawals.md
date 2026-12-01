# Cleaner/worker withdrawals: design (no code written)

User rules (Dec 1, 15:22): staff records it, it comes out of the shift drawer, the admin alone sees the wage balance.

**Staff screen (new page "مسحوبات العاملين")**
- Pick a person from a dropdown (name list) or add a new person once. Enter the amount, optional note, confirm.
- Staff see only their own entries this shift: person, amount, time. No wage, no balance, no totals per person, no drawer figures (the standing rule that staff never see drawer figures holds).
- Needs an open shift. The amount must be above 0. Double-tap safe (idempotency key).
- Success toast only after the server confirms.

**Money effect:** one append-only withdrawal row plus one drawer movement of type Withdrawal in the open shift, created in one database transaction through the existing drawer logic. Expected cash drops by the amount. The shift's blind close stays blind for staff.

**Admin screen:** list of workers, daily wage per worker (history, effective date), per worker: month view with days worked? (see question), total withdrawn, balance. Reversal of a mistaken withdrawal by admin only, with a reason. All wage and balance data is admin-only and enforced in the API.

**Balance and the open question:** "wage minus withdrawn" needs the number of days worked. Without attendance the system cannot know it. Options: (a) admin types days worked for the month, (b) assume every calendar day since a start date, (c) add simple attendance later. He said attendance is not needed now, so (a) is the proposal: the admin enters days worked (or the monthly wage), and the balance is computed.

**Edge cases:** deactivated worker keeps history; duplicate names blocked after normalization; a withdrawal larger than the drawer cash is allowed or blocked? (ask, current withdrawals logic to be checked); reversal puts the cash back in the original shift only if it is still open, otherwise in the open shift.

**Touches:** frontend, backend (C#, new endpoints + staff/admin policies), DB (draft script DRAFT_worker_withdrawals.sql). Backend code is not started and waits for his go on the build-and-test flow.
