# GHOST load and concurrency test (NBomber)

Parallel load on the real API, then the checks that matter more than throughput: the last unit sold once, one invoice
per idempotency key, one session per device, and every sale deducting exactly its recipe.

The request that asked for this said SQLite. GHOST stores its data in **SQL Server** through EF Core, so the test runs
against SQL Server. GHOST is also a **single-PC system**: one API, one database, one till. "Concurrency" here means
parallel HTTP requests against that one environment, which is what can actually hurt it (double taps, retries, two
screens open on the same machine), not a multi-device scale-out.

## Where it runs

`/.github/workflows/load-test.yml`, a separate non-gating workflow. It starts a throwaway SQL Server container, creates
`GHOST_E2E_<run id>`, migrates, seeds the CI users and the venue's starting data, starts the API, runs the load, and
uploads the reports. Nothing touches a real database; no repository secret is used.

Run it by hand with a profile:

| profile | duration | use |
| --- | --- | --- |
| smoke | 1 min | proves the run works after a change |
| standard | 5 min | the default |
| extended | 15 min | the run that says something about stability |
| soak | 30 min | the longest run worth doing on CI |

## Safety

`TargetGuard` refuses to start unless the database server is loopback, the database name matches
`GHOST_E2E_<digits>`, `GHOST_LOAD_CONFIRM_DATABASE` repeats that name exactly, and the API is loopback too. A load test
writes invoices and stock movements; it must never be one typo away from the venue's database.

## What it does

1. **Setup**: opens the business day and a shift, prices the products it will sell at a whole number of EGP (the API
   refuses any invoice whose total is not whole), gives them an opening stock balance, and reads their recipes.
2. **Database phase** (separate NBomber run, no API in the path): one indexed read straight on SQL Server. This is the
   ceiling the API's read scenarios are compared against, which is what separates database pressure from
   business-logic pressure.
3. **API phase**: `catalog-read`, `sales-list-read`, `report-dashboard`, `sale-quote`, `sale-checkout` (unique
   idempotency key per request), `session-cycle` (start then complete on a real device). Ramp first, then hold.
4. **Consistency checks**, read straight from the database rather than through the API:
   - C1 every product's balance change equals the sum of its movement rows;
   - C2 every sale deducted exactly its recipe expansion, computed independently from the catalogue;
   - C3 no duplicate invoice number or idempotency key, and invoice count and total match an independently kept tally;
   - C4 no sellable product went negative (bulk ingredients may, by design: sell and flag);
   - C5 no 5xx or timeout during the load;
   - C6 ten parallel tills buying the last unit: one sale, nine refusals, shelf at zero;
   - C7 ten parallel copies of one idempotency key: one invoice, one deduction;
   - C8 ten parallel starts on one device: one session.

The run exits non-zero only when a consistency check fails. Throughput alone never fails the build; it is reported.

## Reports

`load-results/load-report.md` (what a person reads) and `load-report.json` (machine-readable), plus NBomber's own HTML
report per phase under `load-results/db-phase` and `load-results/api-phase`.

## Licensing (read before changing the version)

NBomber **4.1.0** is the last Apache-2.0 release and is what this project pins. NBomber 5.x and 6.x ship a commercial
licence: 6.x is free for personal and academic use only and states that any use by or for an organisation needs a paid
Commercial Subscription (LICENSE, "2.6 Personal, Academic, and Organizational Use", version 3.2). GHOST is a venue's
business system, so 4.1.0 is the version that can be used without buying anything. If a subscription is bought, moving
to 6.x is a small change: `Scenario.Create`, `Step.Run` and `Response` keep their shape, the `Simulation` helpers are the
same, and the report types moved to `NBomber.Contracts.Stats`.

## Limits

- The generator runs on the same machine as the API and the database in CI, so it competes for CPU with the system under
  test. The numbers compare paths; they are not the venue PC's capacity.
- Checkout takes an exclusive lock on the shift row, so parallel checkouts queue behind each other by design. That is
  right for one till, and it means checkout throughput is bounded by that lock rather than by CPU or SQL Server.
- SQL Server Developer Edition in a container is not the venue's SQL Server Express; timings will differ there.
