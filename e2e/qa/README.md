# Deep QA expansion (Playwright)

An audit of the running product, separate from the gating browser suite. `e2e-browser.yml` runs `e2e/tests` and is the
build's gate; this runs `e2e/qa` under `playwright.qa.config.ts` in its own workflow (`qa-ui-expansion.yml`), against its
own throwaway SQL Server. Nothing here is imported by, or changes, an existing spec.

Run it locally against a stack that is already up (API on :5153, web on :3000, a throwaway database):

    cd e2e
    npm install
    E2E_PASSWORD=<the CI test password> npx playwright test --config playwright.qa.config.ts

Evidence lands in `e2e/qa-artifacts/` (screenshots, per-screen inventory, findings) and `e2e/qa-report/` (HTML report).

## What each file does

| File | What it establishes |
| --- | --- |
| `01-inventory.spec.ts` | Reads every screen from the running app: heading, every visible control with its accessible name, `data-testid` and enabled state, every input, every link, tables, dialogs, page overflow, text cut off by its own box, and a control something is drawn on top of. Writes `inventory-live-*.json` and a screenshot per screen. Fails on a script error, a console error, a 5xx from the app's own API, the "could not load" screen, or a screen with no heading. |
| `02-controls.spec.ts` | Presses every enabled control once and records the effect: dialog, navigation, request, DOM change, native confirm, or nothing. "Nothing" is the finding. Also checks that a dialog closes on Escape and on its own close control. Destructive labels (close shift, refund, delete, log out) and page-leaving labels (print, export) are recorded as skipped, never pressed. |
| `03-states.spec.ts` | Empty state (a search that cannot match), error state (a real 500 on the screen's own endpoint), loading state (a slowed endpoint), long text (a 180-character product name), and empty-form validation (refused or explained, never silently accepted). |
| `04-roles.spec.ts` | A control only the admin may use is not on the staff screen: the POS discount wording, the intake opening-balance payment method, the invoices panel's scope, and no link from the staff shell into the admin area. Every admin sidebar link opens a real screen, and the not-found screen exists for a route that is not one. |
| `05-parity.spec.ts` | A product created through the API is on the products screen with its own name and price, and its detail agrees; a sale made through the API is one invoice on the sales screen with the same total. |

## The two rules this suite follows

**A press with no immediate screen change is not a dead control.** The owner's instruction: a control may open a dialog,
ask for input, or work in the background. Only a press that produces no dialog, no navigation, no request, no DOM change
and no confirm box is recorded as dead.

**Findings are reported before they are enforced.** `qa/baseline.json` holds the findings already known. A run fails only
on a finding that is not in it, so a new dead control turns the audit red the day it appears, while a known one does not
keep it red. Record the current set with:

    QA_UPDATE_BASELINE=1 npx playwright test --config playwright.qa.config.ts

With no baseline committed the first run only reports, which is the intended bootstrap: read the findings, then record
them.

## Known findings at the time of writing (6 Dec 2026)

- The staff top bar's notification bell (`aria-label="التنبيهات"`, `components/staff-dashboard.tsx`) has no handler. The
  admin shell has a real bell (`AdminBell`) with its own panel; the staff one is decoration. Recorded by
  `02-controls.spec.ts`, not fixed here: it is a product change, not a test change.
- Four admin screens carry no `data-testid` at all (devices, audit logs, users and roles, settings), so automation on them
  can only go through Arabic labels and roles. Not a defect; it is why the audit reads accessible names.

## What this suite deliberately does not do

- It does not run the flows the gating suite already owns (money rules, shift closing, refunds, invoices, sessions,
  attendance, the all-products deduction). Those are covered, and a second copy would only double the runtime.
- It does not press controls that change or destroy data, and it does not assert on exact Arabic copy strings: it asserts
  that the screen says something a person can read, which is the promise that survives a copy edit.
