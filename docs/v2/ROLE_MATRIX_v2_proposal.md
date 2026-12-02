# v2 endpoints: proposed roles (for the user's review)

Status: PROPOSAL. The reviewed table in backend/tests/GHOST.Tests/Security/EndpointRoleMatrixTests.cs is NOT edited.
Today 2 tests fail only because these 17 actions are missing from that table. "Current code" = the [Authorize] already on the controller (read from source). "Proposed" = what I recommend. Where they differ or a rule decides it, it is marked DECIDE.

| # | Action (key in the table) | What it does | Current code | Proposed | Note |
|---|---|---|---|---|---|
| 1 | CustomersController.List | list/search customers | Staff+Admin | S | staff need it at checkout |
| 2 | CustomersController.Create | add/get customer by name | Staff+Admin | S | DECIDE: the debt flow creates customers from the cashier screen; if only admin should add customers, make it A |
| 3 | StaffDebtsController.List | customers with debts | Staff+Admin | S | debt amounts per customer are visible to staff. DECIDE: his rule "only admin sees balances" is about workers/drawer; confirm customer debts are ok for staff |
| 4 | StaffDebtsController.RecordPayment | take a debt payment, cash into staff's own open shift | Staff+Admin | S | DECIDE: the old /api/debts payment was admin only; this lets staff collect |
| 5 | SpecialPricesController.List | special price list | Admin | A | |
| 6 | SpecialPricesController.SetProduct | set product special price | Admin | A | money policy |
| 7 | SpecialPricesController.SetRate | set device special hourly rate | Admin | A | money policy |
| 8 | SpecialPricesController.Uses | report of special-price uses | Admin | A | |
| 9 | WorkersController.List | pick list of people | Staff+Admin | S | names only, no balances |
| 10 | WorkersController.Create | add a person | Admin | A | his rule: admin alone adds people |
| 11 | WorkersController.Withdraw | record a withdrawal from the shift drawer | Staff+Admin | S | his rule: staff record withdrawals |
| 12 | WorkersController.Reverse | reverse a withdrawal | Admin | A | |
| 13 | WorkersController.Mine | staff's own entries | Staff+Admin | S | reversed entries hidden from staff |
| 14 | WorkersController.Balances | monthly balances | Admin | A | his rule: only admin sees balances |
| 15 | WorkersController.Entries | all entries for a person | Admin | A | |
| 16 | WorkersController.SetWage | set wage | Admin | A | wage model changes to monthly salary (pending his OK) |
| 17 | WorkersController.SetDays | set days worked | Admin | A | will be replaced by shift hours (pending) |

Summary: 5 DECIDE-free Admin-only money/pricing actions (5-8 plus 10,12,14,15,16,17 = 10 admin), 7 staff-allowed (1,2,3,4,9,11,13). Real decisions: #2, #3, #4.

Ready-to-paste lines for the table once he picks (keys are Class.Method; check the exact class name of the Workers controller, the test uses the type name):
    ["CustomersController.List"] = S, ["CustomersController.Create"] = S,
    ["StaffDebtsController.List"] = S, ["StaffDebtsController.RecordPayment"] = S,
    ["SpecialPricesController.List"] = A, ["SpecialPricesController.SetProduct"] = A, ["SpecialPricesController.SetRate"] = A, ["SpecialPricesController.Uses"] = A,
    ["WorkersController.List"] = S, ["WorkersController.Create"] = A, ["WorkersController.Withdraw"] = S, ["WorkersController.Reverse"] = A, ["WorkersController.Mine"] = S,
    ["WorkersController.Balances"] = A, ["WorkersController.Entries"] = A, ["WorkersController.SetWage"] = A, ["WorkersController.SetDays"] = A,
