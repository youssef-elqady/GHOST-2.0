# GHOST backend v2 (customers, staff debts, special prices, worker withdrawals)

STATUS: UNBUILT and UNTESTED. Written without a compiler (no dotnet here). Level = "exists in code". Branch wip/v2-features, local only.
Nothing here touches a database. The EF migration is NOT created (waits for your approval of the two SQL drafts).

## What exists (new files)
- Domain: Customer, Worker, WorkerWage, WorkerMonthDays, WorkerWithdrawal, NameNormalizer (same fold as the frontend).
- Domain edits: Product.SpecialPrice, DeviceRate.SpecialHourlyRate, Sale.CustomerId / IsSpecialPrice / SpecialPriceDifference (+ LinkCustomer, MarkSpecialPrice).
- Application: CustomersHandler, StaffDebtsHandler, SpecialPricesHandler, WorkersHandler (+ store interfaces).
- Infrastructure: EF configurations (customers, workers, wages, month days, withdrawals; Product/DeviceRate/Sale columns), 4 stores, DbSets.
- API: CustomersController, StaffDebtsController, SpecialPricesController, WorkersController, DI lines in Program.cs.
- Tests (new, additions only): tests/GHOST.Tests/V2/NewDomainTests.cs (pure domain: name folding, customer, withdrawal, wage/days, product special price).

## Endpoints (match lib/api-v2.ts in the frontend)
Staff or admin: GET/POST /api/customers; GET /api/staff/debts; POST /api/staff/debts/{customerId}/payments; GET/POST /api/workers; POST /api/worker-withdrawals; GET /api/worker-withdrawals/mine.
Admin only: GET /api/special-prices; PUT /api/special-prices/products/{id}; PUT /api/special-prices/device-rates/{id}; GET /api/special-prices/uses?date=; GET /api/workers/balances?month=; PUT /api/workers/{id}/wage; PUT /api/workers/{id}/days.

## NOT written yet (needs your decision or more time; the features do not work end to end without these)
1. Checkout integration: SaleHandler / CheckoutCommand must accept CustomerId + SpecialPrice, price lines with Product.SpecialPrice, store NormalizedUnitPrice, call sale.MarkSpecialPrice(customerId, normalTotal - specialTotal), and for debt sales call sale.LinkCustomer. Staff must NOT be able to send special prices; the server computes them from the list.
2. Session start: Session needs UsesSpecialPrice + SpecialCustomerId (SQL draft section 6) and SessionLifecycleHandler.Start must pick DeviceRate.SpecialHourlyRate once, at start only, for the first segment's AppliedHourlyRate.
3. The API field for the invoice colour (isSpecialPrice on the sale DTO) and the "debt" colour already works from debtAmount.
4. EF migration + model snapshot (after you approve the SQL). Until then the model has changes without a migration: apps that run Migrate() may refuse to start ("pending model changes"). Do not run the API against a real DB before that step.
5. Worker withdrawal reversal (the ReversalOfId column exists, no code uses it).
6. zz13 e2e spec (staff get 403 on debts) must be updated for GET /api/staff/debts (staff are now allowed there; /api/debts stays admin only).

## Assumptions I made (change any you disagree with)
- A special price above the normal price is refused.
- Debt payments by staff go to the staff member's OWN single open shift, apply to that customer's oldest open invoices first, one drawer movement, one DebtPayment row per invoice (key "{key}:{n}", so the client key is limited to 56 chars).
- A withdrawal above the drawer cash is REFUSED (existing Shift.RecordCash rule). Your answer on this is still pending.
- Admin can also call the staff endpoints (policy StaffOrAdmin); the admin's own open shift would be used.
- Balance: wage in force on the LAST day of the month x days worked in the month - withdrawals in that Cairo-time month. A mid-month wage change applies to the whole month.
- Unique-name races rely on PersistenceConflictException for unique-index violations. I have not checked that UnitOfWork maps unique violations to it.

## Step by step: build and test on your machine (after you have reviewed; nothing here touches your real DB)
1. cd backend ; git switch wip/v2-features (the branch is local to this sandbox: I will hand you the commit/patch, not push).
2. dotnet build  (expect possible compile errors: send me the full output, I fix them)
3. dotnet test tests/GHOST.Tests  (new tests are in V2/NewDomainTests.cs; all old tests must still pass)
4. Review the SQL drafts: DRAFT_customers_special_prices.sql and DRAFT_worker_withdrawals.sql. Run them ONLY on a scratch copy of the DB, after a backup.
5. Only after you approve each script: I prepare the EF migration; you run it on the scratch DB; then the integration tests in tests/GHOST.SqlServer.Tests.

## UPDATE (HEAD after this note): integration code added, still UNBUILT
Added: checkout (customerId + specialPrice flag; server reads Product.SpecialPrice; staff never send prices; SaleItem.NormalUnitPrice; Sale.IsSpecialPrice + SpecialPriceDifference; a name-only debt from an older client is attached to a customer found or created by folded name), session start with special rate (StartSessionRequest.SpecialCustomerId; rate read from the admin list once at start; Session.UsesSpecialPrice/SpecialCustomerId; refuses when the device has no special rate), transfer of a special session keeps the special rate when the destination has one (else normal rate, ASSUMPTION), isSpecialPrice + customerId on SaleDto, withdrawal reversal (POST /api/worker-withdrawals/{id}/reverse, admin only, reason required, cash back via an Adjustment-In to the original shift if open else the single open shift; reversal row has Reason; balances subtract reversals; staff "mine" hides reversed entries), WorkerWithdrawals.Reason column in the SQL draft.
Special price difference counts product lines only. A session's special rate difference is NOT counted in SpecialPriceDifference (gaming amount is frozen from segments).
e2e: zz13 needs NO change (/api/debts stays admin-only, name-only checkout still works). New spec e2e/tests/zz14-v2-staff-debts-special-withdrawals.spec.ts (UNRUN, needs a throwaway DB after the migration).
Frontend: invoice flag 'special' (teal, label "سعر خاص", priority debt > special > discount); Arabic rules and audit labels added because two existing guard tests scan the backend and fail on unlabeled messages (I added entries, changed no test).
Still not done: admin UI button for the reversal, EF migration + snapshot, anything compiled/run.

## Correction (Dec 1, 3:52 PM): people, not "workers"
Rule from the user: the admin alone adds people. A withdrawal is recorded against any person, a staff cashier or a helper. Each person has an admin page with the total withdrawn, the wage and the balance.
- Worker entity (table kept as `Workers`) gains nullable `LinkedUserId` (FK Users, unique filtered index). Null = helper. Set = a staff cashier's own account. One staff account maps to one person.
- `POST /api/workers` is now AdminOnly, body `{ name, linkedUserId? }`. Staff keep `GET /api/workers` (the pick list) and `POST /api/worker-withdrawals`. The frontend no longer has an add-name box on the staff page.
- New admin endpoint `GET /api/workers/{id}/withdrawals?month=` lists every entry (reversals included) with cashier, note and reason.
- Balances DTO gains `isStaffAccount`. Balance rule is unchanged: wage x days worked - withdrawals (reversals subtract).
- Two new server messages (Arabic rules added): linked staff account not found; account already linked.
- Not done: a person cannot be deactivated or renamed yet (IsActive column exists, no endpoint). The admin form relies on the server to refuse a staff account that is already linked.
- SQL draft updated (LinkedUserId, FK, unique filtered index). Still unapplied. EF migration/snapshot still held and must be regenerated to include the column.
- Evidence: backend UNBUILT (exists in code). Frontend: tsc, eslint, node tests (67), next build ok; screenshots from a mocked API only.

## UPDATE Dec 2 (builds and tests now run; dotnet 10.0.404 available)
- Salary model replaced (user decision, Dec 2): monthly salary set by admin. earned = monthlySalary / 30 x shifts; shifts = open cashier hours / 12 (staff accounts, from their shifts opened in the Cairo month; an open shift counts up to now), helpers without an account use the admin-entered days as shifts. Rounding is an assumption: shifts and earned to 2 decimals, half away from zero. Salary in force on the month's last day applies to the whole month (still an unconfirmed assumption). No cap above 30 shifts.
- Column renamed WorkerWages.DailyWage -> MonthlySalary. API: PUT /api/workers/{id}/wage body is now { monthlySalary, effectiveFrom }. Balances DTO: monthlySalary, hoursOpen, shifts, shiftsFromCashier.
- Migrations V2A_CustomersSpecialPrices + V2B_WorkerWithdrawals exist (never applied to any DB). V2B was regenerated once (never applied) to carry MonthlySalary. Idempotent scripts: docs/v2/generated/V2A.sql, V2B.sql.
- Golden vectors: docs/v2/golden-vectors.json is the expert's file, unchanged. Its workerBalance section is SUPERSEDED by docs/v2/golden-vectors-salary.json.
- DRAFT_*.sql are superseded and defective; do not run. No backfill (no real data).
