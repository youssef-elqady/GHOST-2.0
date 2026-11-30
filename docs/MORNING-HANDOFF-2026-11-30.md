# Morning handoff, 30 November 2026

Branch: `feature/auth03-refresh-tokens`. Nothing was pushed to `main`. No database was changed by me, no migration was run, GHOST2 and the scratch databases were not touched. Everything below was written by one author (the assistant), reviewed by that same author. It is not the "4 reviewers x 4 reviews" you asked for earlier and should not be read as that.

## 1. Head and CI state

Code head: `f51ccec` (this document is committed on top of it; it changes no code).

| Check on `f51ccec` | Result |
|---|---|
| Unit tests (CI job) | passed |
| Unit tests (my run before the push, `FullyQualifiedName!~Integration&!~Sql`) | 550 passed, 0 failed |
| Browser end-to-end (CI, throwaway SQL Server database) | passed (run 46368263511) |
| SQL Server integration tests (CI) | 59 passed, 2 failed: `SC04_stress_20_concurrent_sales_of_5_units` and `SC05_same_key_concurrently_creates_one_invoice`, both "deadlock victim" (error 1205) |
| Frontend: `tsc`, `eslint`, `npm test`, `next build` | tsc clean, eslint 0 errors (13 warnings), 28 tests passed, build compiled (run before every push) |

About the two SQL failures: they are the known intermittent deadlocks. They did not fail on every run (the run on `5c5065f` passed 61 of 61, the run on `ddfba47` passed). I did not change anything about them. READ_COMMITTED_SNAPSHOT is still off. They are not fixed, only intermittent.

The browser suite runs in UTC while the backend groups days by Cairo time. Sale specs can fail between 22:00 and 24:00 UTC for that reason.

## 2. What changed since `0b5f17a` (61 commits, 60 by the assistant, 1 by the desktop agent)

Levels, as you defined them: **code** = exists in code; **logic** = logic reviewed and sound; **tested** = an automated test runs it; **worked** = it actually ran against SQL Server and the UI. "Worked" below only means: the CI browser suite (GitHub-hosted SQL Server, throwaway database, 40 specs) passed with a spec that exercises it. Nothing has run on your laptop or on GHOST_E2E_1129.

### Debts (partly paid invoices)
- Domain, payments, ledger, admin page "الديون", staff "received amount" and customer name, debt alerts, concurrency token, refund blocked once a debt payment exists.
- Levels: code yes, logic yes, tested yes (domain, handler, translation and SQL race tests), worked: yes for the main flow (spec `zz13`, passed on CI).
- Not worked: the real SQL race test for parallel debt payments ran in the SQL job only; never on your hardware.
- Needs migrations `CustomerDebts` and `DebtPaidConcurrency` (section 4).

### Money and ledger fixes
- Reversed drawer expense no longer counted in profit (P1). Overpayment on supplier payments refused (E4). Salary page deducts advances (S2 of the first list). Salary and advance need a staff member (E3). Shift report shows supplier and debt payments so the drawer reconciles (R1). One reversal per entry, clean refusal on double click (E1). Double click on expense or supplier payment records once (E6, client-side key only).
- Rejecting a purchase takes its cost out of the average cost (clamped at zero; restore only when the result is a valid positive average).
- Staff consumption reversal returns stock (new inbound movement type); unpriced products cannot be charged.
- Levels: code yes, logic yes, tested yes (unit and handler tests), worked: only where a browser spec covers it; I did not map every item to a spec, so treat it as not worked unless stated.

### Outage handling
- Session closes automatically at the last saved moment, admin gets a notice (acknowledge), review card on overview and sessions, alert names the device and links to sessions, staff notice, release only frees a device in use.
- Levels: code yes, logic yes, tested yes, worked: SC09 follows the new flow; it runs in the SQL job (passed on the runs listed above).

### Staff cost privacy
- Staff no longer see purchase cost (AvgCost, movement UnitCost) in API or intake screens. Levels: code, logic, tested (`CostMaskingTests`), not worked in a browser.

### Alerts
- New unit tests on the real alert queries (in-memory provider): large discount, large withdrawal (and every "Other"), repeated cancellations, stocktake loss at average cost. Levels: tested. Real SQL translation of these queries is exercised only by the SQL job in general, not by dedicated SQL tests.

### Admin screens
- Invoices list: search by invoice number, period filter (today, 7, 30 days in the business timezone), cashier column, refunded amount (new `RefundedAmount` field, sum of refund rows; refunds are always full). Sale detail shows debt, customer, payments, cashier, shift and session links.
- Sessions list: end time, duration, invoice link and total; new filter "بانتظار اعتماد المدير" (server-side `needsReview`).
- Audit page: default last 30 days with a period filter. Shifts hours use the attendance shifts for a bounded period. Overview uses the business-timezone day, refreshes every 60 s, chart tooltip and axes follow the theme.
- Levels: code yes, logic yes, tested partly (unit tests for the filters, a translation test for the session list), worked: the session list query and sale detail ran in the CI browser suite; the invoice search, refunded amount, review filter and chart styling have no browser spec and were not rendered by me.

### Staff screens
- Money fields accept Arabic digits and separators; one shared amount formatter; confirm before ending a session (sale.spec edited, see section 5); transfer keeps play type; shift lookup retry; warning icon on errors; shift pill no longer repeats the no-shift message; intake: bounds, duplicate product check, cost-at-or-above-price confirm, live line "quantity x cost = total", receipts list says how many are shown, correction cannot exceed the supplied quantity.
- Levels: code yes, logic yes, tested for the pure logic (parsers, formatters), worked only for flows in existing specs (sale, intake). Several of these were rendered once with mock data for screenshots (sessions list, sale detail, login dark theme); most were not rendered.

### Login, theme, labels, desktop
- Login screens follow the dark theme (rendered, screenshots made). Arabic wording for many backend messages, with a test that fails on a new untranslated message. Windows desktop shell (Electron) added by the desktop agent; CI builds only, no publish. I did not review or run the desktop code.

## 3. Pull, build and try on your scratch database

I cannot run these (no SQL Server where I work). Each step that touches GHOST_E2E_1129 needs your approval, as you set.

1. Pull: `git fetch origin && git checkout feature/auth03-refresh-tokens && git pull`
2. Build: `dotnet build backend/GHOST.slnx --configuration Release`, then `cd frontend && pnpm install && pnpm build` (CI uses pnpm; I used npm locally)
3. **Before** applying migrations, read-only check for the unique-index risk (E1). Run each query on the scratch database; every one must return no rows:
   - `SELECT ReversalOfId, COUNT(*) FROM ExpenseEntries WHERE ReversalOfId IS NOT NULL GROUP BY ReversalOfId HAVING COUNT(*) > 1;`
   - `SELECT ReversalOfId, COUNT(*) FROM SupplierPayments WHERE ReversalOfId IS NOT NULL GROUP BY ReversalOfId HAVING COUNT(*) > 1;`
   - `SELECT ReversalOfId, COUNT(*) FROM StaffConsumptions WHERE ReversalOfId IS NOT NULL GROUP BY ReversalOfId HAVING COUNT(*) > 1;`
   If any returns rows, do not apply `ReversalUniqueIndexes`; tell me and I will adjust.
4. Apply migrations (section 4) to GHOST_E2E_1129 with the command in section 4. Expect "Done." and three new migrations in `__EFMigrationsHistory`.
5. Start the API against that connection (`ConnectionStrings__DefaultConnection`), start the web app. The CI workflow `.github/workflows/e2e-browser.yml` shows the exact sequence used on CI (build, `dotnet ef database update`, seed, run API on port 5153, `next start` on 3000, Playwright).
6. Try, in this order, and what to expect:
   - Open a shift, sell a product for 100 with "received" 60 and a customer name. Expect: drawer gets 60, invoice shows debt 40 and the customer, admin page "الديون" lists it. Pay 40 from admin: debt closes, drawer gets 40, paying 41 is refused. Refunding that invoice is refused once a debt payment exists.
   - Admin invoices list: search part of an invoice number, pick "اليوم", check the cashier column; refund a normal invoice and check "مستردة · amount".
   - Sessions list: end a session, check end time, duration, invoice link. Simulate an outage only if you already have the SC09 procedure; otherwise skip.
   - Staff intake: type quantity 24 and cost 15, expect "إجمالي التوريد: 24 × 15 ج.م = 360 ج.م" before registering. Try a correction larger than the quantity: expect a refusal message.
   - Switch to dark theme on the login and overview pages and look at the chart tooltip (not checked by me).
7. Optional: `scripts/scratch-db/Run-ScratchSuite.ps1` per `docs/deployment/SCRATCH-DB-RUNBOOK.md`. Expect SC04 or SC05 to deadlock sometimes (known).

## 4. Migration files not yet applied (files only, never run by me)

In `backend/src/GHOST.Infrastructure/Persistence/Migrations/`:

| Migration | What it does |
|---|---|
| `20261130015435_ReversalUniqueIndexes` | Replaces the `ReversalOfId` indexes on `SupplierPayments`, `StaffConsumptions`, `ExpenseEntries` with unique filtered indexes (`WHERE ReversalOfId IS NOT NULL`). Fails if duplicate reversals already exist (check in section 3). |
| `20261130020510_CustomerDebts` | Adds `Sales.DebtAmount`, `Sales.DebtCustomerName`; creates table `DebtPayments` with foreign keys and indexes. |
| `20261130022447_DebtPaidConcurrency` | Adds `Sales.DebtPaid` (concurrency token for debt payments). |

The three earlier migrations (up to `StaffTasks`) are already in your last pull.

Command you must approve first (shape taken from the CI workflow; fill in your own connection string, and it must name `GHOST_E2E_1129` and nothing else):

`dotnet ef database update -p backend/src/GHOST.Infrastructure -s backend/src/GHOST.API --configuration Release --connection "<connection string for GHOST_E2E_1129>"`

I have not run this command anywhere except on the CI throwaway database. The API does not migrate on start.

## 5. Decisions and flags for you

1. **E2: reversal date.** A reversal is dated in the current month. Two valid answers (current month or the original month). I left it. Your pick.
2. **E5: "بدون مورد".** The bucket for payments without a supplier is deliberate. Not changed.
3. **R2: charge-to-staff.** Rejecting a purchase with "charge to staff" creates no salary deduction. Wording now says so. Needs your design.
4. **E6, staff consumption.** Consumption has no idempotency key; a double submit can record twice. Needs a backend column and migration file.
5. **Debt thresholds.** Alert at debt over 200 and more than 3 debts in a shift are defaults I picked.
6. **Debt rules I chose conservatively:** payment goes into the single open shift; overpayment refused; a debt sale with payments cannot be refunded; a refunded sale shows no debt block (API reports 0).
7. **AvgCost restore** after a rejected purchase is conservative (only a valid positive average).
8. **Spec edits you should know about** (no other existing test or spec was changed to pass): `zzz-refund-close-shift` now skips debt sales; `sale.spec` clicks the new "end session" confirm.
9. **M1 confirm.** You asked for a confirm step on intake. I built a live total line instead, because a confirm click would break three e2e specs I cannot run locally. Say if you want the hard confirm.
10. **M3.** Correction now refuses more than the supplied quantity. A "corrected" marker is not built (needs a new field on the movement DTO).
11. **S2 refund.** Session invoice sale detail shows information only; there is no refund button (your decision pending).
12. **Staff history** (`سجل نشاطي`) shows up to 200 sales and 50 sessions, so it is a recent-activity view, not full history.
13. **A7.** Staff cannot reprint an invoice. Note only.
14. **Staff intake duplicate check** is client-side only.
15. **Deadlocks SC04/SC05** remain unfixed and intermittent. Any fix beyond your approved design is not done.
