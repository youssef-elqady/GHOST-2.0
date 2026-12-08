# GHOST — UI inventory and functional QA audit

Measured from `wip/v2-features` at `184647c` (8 Dec 2026) by `scripts/gen-ui-inventory.mjs`, which reads `frontend/app`,
`frontend/components` and the spec files. The machine-readable version of this file is `docs/qa/ui-inventory.json`, and it
is generated, not written: run `node scripts/gen-ui-inventory.mjs` after a screen changes, and `--check` in a review to
prove the committed file still matches the source. The section 2 table below is rendered from the earlier `989b822` pass;
for current per-screen numbers read the JSON.

One note on scope: the request arrived as a long specification and the last part of it was cut off at "Use stable test data
and deterministic visual conditions. Avoid flaky". Everything up to that point is answered here. If there were more
sections after it (data verification, the findings report format, deliverables), they were not received.

## 1. The product as measured

| | |
| --- | --- |
| Routes in the Next.js app | 34 (25 admin screens, 1 staff screen with 10 sections, 6 detail routes, login, unknown-route fallback) |
| Screens a person can reach | 35 (25 admin + 10 staff sections) |
| Buttons across those screens | 297 |
| Inputs, selects and textareas | 192 |
| Links | 47 |
| Distinct `data-testid` values | 225 |
| Existing spec files | 57, holding 76 test declarations (a few are parameterised by viewport, so a CI run counts more) |
| Existing tests that close a shift | 6 specs tagged `@closes-shift`, run in their own serial pass |
| Existing tests outside the gate | 1 (`zzzz-consistency`, its own workflow) |

The architecture is what the request assumed: Next.js frontend, .NET API, Electron shell, SQL Server, Playwright, with
`data-testid` as the automation selector. FlaUI does not apply and nothing in this work introduces it.

## 2. Every screen, with what is on it

`buttons / inputs / testids` are counted from the source; `specs` is how many of the existing spec files name that
screen. `—` in the specs column means no existing spec names it directly (see QA-03).

| Screen | Route | Role | Buttons | Inputs | Test ids | Specs |
| --- | --- | --- | --- | --- | --- | --- |
| نظرة عامة | `/admin` | Admin | 8 | 4 | 17 | — |
| التحليلات | `/admin/analytics` | Admin | 2 | 0 | 1 | 3 |
| الجلسات | `/admin/sessions` | Admin | 5 | 3 | 2 | 4 |
| الأجهزة | `/admin/devices` | Admin | 8 | 10 | 0 | 5 |
| المنتجات | `/admin/products` | Admin | 20 | 17 | 11 | 10 |
| المخزون | `/admin/inventory` | Admin | 20 | 17 | 11 | 5 |
| الأقسام والخامات | `/admin/catalog` | Admin | 21 | 19 | 15 | 4 |
| الخامات | `/admin/ingredients` | Admin | 5 | 7 | 2 | 3 |
| الموردون | `/admin/suppliers` | Admin | 11 | 5 | 8 | 6 |
| المبيعات والفواتير | `/admin/sales` | Admin | 5 | 3 | 2 | 8 |
| الديون | `/admin/debts` | Admin | 4 | 6 | 13 | 5 |
| الأسعار الخاصة | `/admin/special-prices` | Admin | 4 | 3 | 5 | 3 |
| العاملون والمسحوبات | `/admin/workers` | Admin | 10 | 6 | 15 | 7 |
| الموظفون | `/admin/employees` | Admin | 2 | 0 | 1 | 4 |
| الشيفتات | `/admin/shifts` | Admin | 3 | 1 | 6 | 9 |
| مطابقة الخزينة | `/admin/cash-reconciliation` | Admin | 3 | 1 | 6 | 4 |
| التحصيل | `/admin/collections` | Admin | 6 | 2 | 15 | 5 |
| الحضور وساعات العمل | `/admin/attendance` | Admin | 10 | 2 | 10 | 3 |
| المهام | `/admin/tasks` | Admin | 2 | 4 | 5 | 4 |
| الأرباح | `/admin/profit` | Admin | 6 | 0 | 19 | 7 |
| المصروفات | `/admin/expenses` | Admin | 5 | 10 | 7 | 6 |
| التقارير | `/admin/reports` | Admin | 2 | 0 | 1 | 6 |
| سجل التدقيق | `/admin/audit-logs` | Admin | 3 | 3 | 0 | 4 |
| المستخدمون والصلاحيات | `/admin/users-roles` | Admin | 6 | 5 | 0 | 5 |
| الإعدادات | `/admin/settings` | Admin | 4 | 5 | 0 | 4 |
| الرئيسية | `/` | Staff or Admin | 21 | 2 | 9 | 3 |
| الأجهزة والجلسات | `/` | Staff or Admin | 35 | 6 | 9 | 7 |
| الطلبات والمنتجات | `/` | Staff or Admin | 24 | 8 | 32 | 15 |
| توريد المخزون | `/` | Staff or Admin | 13 | 22 | 12 | 5 |
| الفواتير والمدفوعات | `/` | Staff or Admin | 4 | 3 | 3 | 4 |
| الديون | `/` | Staff or Admin | 3 | 3 | 1 | 2 |
| مسحوبات العاملين | `/` | Staff or Admin | 3 | 7 | 1 | — |
| مشروباتي | `/` | Staff or Admin | 1 | 3 | 3 | 1 |
| شيفتي | `/` | Staff or Admin | 2 | 3 | 7 | 9 |
| سجل نشاطي | `/` | Staff or Admin | 18 | 2 | 2 | 5 |

The six detail routes (`/admin/shifts/:recordId`, `/admin/sessions/:recordId`, `/admin/sales/:recordId`,
`/admin/debts/:recordId`, `/admin/devices/:deviceId`, `/admin/suppliers/:recordId`, plus `/admin/employees/:recordId`) have
no id until a row is opened, so the audit reaches them the way a person does: by pressing the row.

Roles are enforced in the shell, not per control: `AdminShell` sends a non-admin back to `/`, and `StaffGate` sends an
admin to `/admin`. Within the staff screens, `isAdmin` decides whether the discount wording, the intake opening-balance
payment method, the invoice totals and the refund-to-stock choice exist at all.

## 3. What the existing suite already covers

Reading all 56 files, coverage is much deeper than "71 tests": the money rules (whole versus fractional amounts, the
money shape on two screens, staff blind to drawer cash, stale-balance refusal, reversal once), shift open and close,
refunds, sessions including the timed at-limit flow and the movie rate, attendance and its 20:00 card, debts by person,
special prices, suppliers, stock intake, the ingredients cycle, dark mode, print and PDF, accessibility, performance, no
sideways scroll at 1366/1280, dialogs fitting at 1366x768, Arabic-only copy, routing between the two portals, and a
consistency spec that reconciles every number of one venue day against every other.

What it does not do, and this work adds:

- **No spec presses every control.** The flow specs press the controls their scenario needs. Nothing established that a
  button on a screen no scenario visits does anything at all.
- **No spec forces the error, empty or loading state of an admin screen** (only the staff POS has one: `zza-pos-load-error`).
- **No spec checks that an admin-only control is absent from the staff screen.** `zz11-staff-money-access` checks the API
  returns 403; the screen side was never checked.
- **No spec reads a value back from the screen and compares it to the API** except the money shape and a handful of
  totals inside flows.
- **No live inventory exists.** The set of routes and controls was known from the source, not measured from the running app.

## 4. Findings

### QA-01 — the staff notification bell does nothing (real defect, low severity)

`components/staff-dashboard.tsx:234` renders
`<button className="icon-button notification" aria-label="التنبيهات"><Bell size={19} /></button>` with no handler. The
admin shell has a real bell (`components/admin-bell.tsx`) with its own panel. On the staff screen, pressing it produces
no dialog, no navigation, no request and no change on screen.

Reproduce: log in as `e2e_staff`, press the bell in the top bar, nothing happens.

It is the only control in the product that this audit found with no handler: no `onClick={() => {}}`, no empty arrow
body, no `href="#"`, and no link with an empty destination anywhere in `frontend/app` or `frontend/components`.

Owner's decision: wire it to the same alerts the admin bell shows, or remove it. Not fixed here, because it is a product
change and this work is a test expansion.

### QA-02 — four admin screens have no `data-testid` at all (info)

Devices, audit logs, users and roles, and settings contain zero `data-testid` attributes. Automation on them can only
address controls by Arabic label or ARIA role, so a copy change breaks those tests. Every other admin screen has between
1 and 19. Worth adding as each screen is next touched.

### QA-03 — two screens no existing spec names (info)

The admin overview and the staff worker-withdrawals section are never named by a spec file. Both are exercised
indirectly (every spec that logs in lands on `/admin`, and `saleb-overview` reconciles its chart against the reports;
withdrawals are driven through the API in `zz14-v2` and `zz9`). The new inventory and control audit walk both directly.

## 5. What was added

Five specs under `e2e/qa`, their own config `e2e/playwright.qa.config.ts`, and their own non-gating workflow
`.github/workflows/qa-ui-expansion.yml`. No existing spec, config or workflow was modified.

| File | What it establishes |
| --- | --- |
| `qa/01-inventory.spec.ts` | Reads every screen from the running app: heading, every visible control with accessible name, `data-testid` and enabled state, every input, every link, tables, dialogs, page overflow, text cut off by its own box, and a control something is drawn on top of. Writes `inventory-live-*.json` and a full-page screenshot per screen. Fails on a script error, a console error, a 5xx from the app's own API, the "could not load" screen, or a missing heading. Also fails when the sidebar offers a screen that `qa/screens.ts` does not walk. |
| `qa/02-controls.spec.ts` | Presses every enabled control once and records the effect: dialog, navigation, request, DOM change, native confirm, or nothing. "Nothing" is the finding. Checks that every dialog closes on Escape and on its own close control. Destructive labels (close shift, refund, delete, log out) and page-leaving labels (print, export) are recorded as skipped, never pressed. |
| `qa/03-states.spec.ts` | Empty state (a search that cannot match), error state (a real 500 on the screen's own endpoint), loading state (a slowed endpoint), long text (a 180-character product name), and empty-form validation (refused or explained, never silently accepted). |
| `qa/04-roles.spec.ts` | Admin-only controls are absent from the staff screens (POS discount wording, intake opening-balance payment method, invoices panel scope, no link into the admin area), every admin sidebar link opens a real screen, the not-found screen exists, and the role under the account name is Arabic. |
| `qa/05-parity.spec.ts` | A product created through the API is on the products screen with its own name and price and its detail agrees; a sale made through the API is one invoice on the sales screen with the same total. |

Two rules the suite follows, both taken from the request:

- **A press with no immediate screen change is not a dead control.** It counts as working when it opens a dialog,
  navigates, sends a request, changes the DOM, or raises a confirm box.
- **Findings are reported before they are enforced.** `qa/baseline.json` holds the findings already known; a run fails
  only on a finding that is not in it, so a new dead control is red the day it appears while a known one does not keep
  the audit red. With no baseline committed, the first run reports only.

Screenshots, the live inventory and the findings are uploaded as the `qa-ui-expansion` artifact. The workflow uses a
throwaway SQL Server on the runner's loopback, a random password, no repository secret, and the same seed the other
workflows use; it never touches `GHOST2` or the owner's machine.

## 6. What is still not covered, and why

- **A database read that bypasses the API.** There is no test-only query endpoint (only `/api/test/clock`), so "does the
  screen match the database" is answered through the API that reads that database. Adding a SQL reader to CI would mean a
  second connection path into the test database for no extra truth.
- **Every state on every screen.** The state matrix covers products, sales and workers, which is where the three list
  shapes live. Extending it to all 25 screens multiplies the runtime for the same three code paths.
- **The Electron shell.** `desktop/` has its own Playwright config and the `desktop-windows` workflow; a browser suite
  cannot open it.
- **Flakiness under load.** The audit presses ~300 controls in sequence in a single worker; on a slow runner the control
  spec is the long pole (the config allows 150 minutes end to end).
