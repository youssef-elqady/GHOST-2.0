# GHOST business-rules oracle and rule tests

Two projects, deliberately outside `backend/GHOST.slnx` so nothing here can gate the existing CI:

- **`backend/tests/GHOST.Oracle`** - the owner's rules written as plain arithmetic. It references **no GHOST assembly**,
  so a test can never compare the application with itself. Other QA work (mutation testing, load testing) can reuse it.
- **`backend/tests/GHOST.Oracle.Tests`** - xUnit tests in the twelve categories the owner asked for. Each one compares
  the application with the oracle, over generated cases where that is possible, instead of a handful of examples.

## Categories

| Folder | Category | What it pins down |
| --- | --- | --- |
| `Financial` | Financial | basket totals, what reaches the drawer, partial payment and debt |
| `Invoice` | Invoice | subtotal/discount/total/paid, whole-pound rule, gaming line, printing |
| `Discount` | Discount | per-kind caps, percent rounds down, zero-total setting, approval and reason |
| `Refund` | Refund | five minutes, products only, own shift, cash from the open shift, never twice |
| `Session` | Session | per-second billing with one rounding, time limits, moves, play-type change, cancel |
| `Shift` | Shift | expected cash, idempotent movements, close classification, one open shift |
| `Inventory` | Inventory | weighted average cost, stock floor, bands, stocktake, prices, barcodes |
| `Recipe` | Recipe | ingredient usage per serving, negative stock allowed, staff consumption |
| `Permissions` | Permissions | who may void, refund, discount, set a special price, correct a debt |
| `DatabaseIntegration` | DB integration | the EF model contract the rules rely on (precision, unique and filtered indexes) |
| `Recovery` | Recovery | power outage never billed, automatic close, admin's later decision |
| `Reporting` | Reporting | net revenue, gross and net profit, margin, gaming split, expense spread, venue day |

`KnownDefects/` holds tests that state the approved rule and currently fail because the product breaks it. They are
marked `Category=KnownDefect` and run separately, so the rule suite stays green while a real defect stays visible.

## Running it

```bash
dotnet test backend/tests/GHOST.Oracle.Tests/GHOST.Oracle.Tests.csproj -c Release \
  --filter "Category!=KnownDefect"

dotnet test backend/tests/GHOST.Oracle.Tests/GHOST.Oracle.Tests.csproj -c Release \
  --filter "Category=KnownDefect"
```

Coverage (Cobertura XML, product assemblies only, migrations excluded):

```bash
dotnet test backend/tests/GHOST.Oracle.Tests/GHOST.Oracle.Tests.csproj -c Release \
  --settings backend/tests/GHOST.Oracle.Tests/coverlet.runsettings \
  --collect:"XPlat Code Coverage" --results-directory artifacts/coverage
```

`.github/workflows/oracle-tests.yml` runs both halves on every push to `wip/v2-features` and on demand, builds the
HTML coverage report and uploads it as an artifact. It is additive and non-gating.

## Rules that are written down here

`SessionBillingRules`, `DiscountRules`, `DrawerRules`, `InventoryRules`, `RecipeRules`, `DebtRules`, `PayrollRules`,
`ReportRules`, `PolicyRules` and `Money`. Each one carries the owner's decision and its date in a comment. When a rule
changes, the oracle changes first and the tests show exactly which behaviour moved.
