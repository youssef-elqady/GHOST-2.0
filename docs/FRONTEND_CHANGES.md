# Frontend calm UI changes

## Phase 0: baseline (2026-12-01)

Branch: `feature/frontend-calm-ui`, created from `39f0cb2` on `feature/auth03-refresh-tokens`. No existing commits were rewritten.

Actual commands run in `frontend/` before changes:

| Command | Result |
| --- | --- |
| `npx tsc --noEmit` | Exit 0, no errors |
| `npx eslint .` | Exit 0, 0 errors, 12 warnings |
| `node --experimental-strip-types --test tests/*.test.mts` | Exit 0, 34 passed, 0 failed |
| `npx next build` | Exit 0 |

The supplied baseline of 13 warnings and 33 tests describes a different revision. The current warning locations are admin-attendance (one unstable memo dependency), staff-dashboard (ten unused icons), and ui/card (one unused type import).

Read current API types, existing refresh and server-message tests, shared StaffDialog, shared admin load/status helpers, and current STATE documentation. STATE contains historical sections; its older findings are not treated as current defects without reading the current code.

## Phase 1: patch reconciliation

`ghost-frontend-resilience.patch` was not attached to the request and is not in this checkout. The requested five transient-refresh tests are also absent. Auth edits are blocked on the actual patch, not recreated from a description.

Findings already present at baseline:
- `app/error.tsx`, `app/global-error.tsx`, `app/not-found.tsx`, and `app/loading.tsx` already exist. Their exact equivalence to the missing patch is not verified.
- `refreshAccessToken` already distinguishes unavailable refresh from an explicit invalid-session response, uses a read-only readiness probe, and avoids replaying an ambiguous rotating refresh token. This is code inspection, not a claim that the requested patch is applied.
- `StaffDialog` already has dialog semantics, Escape, a focus trap, background focus containment, and return-to-opener behavior. Heading association and a shared Drawer remain under review. No scanner timing heuristics are accepted.

## Work ownership

- Integration: baseline, patch reconciliation, error presentation, screen-by-screen calm UI, integration review, final verification.
- Money work: POS price recheck and piaster totals, CSV totals, Cairo timezone, reconciliation comment. Returned as small frontend-only patches for review.
- Accessibility work: shared dialog/drawer behavior, without printable-key or timing guards. Returned as a patch for review before screen migration.

## NOT VERIFIED

- Missing resilience patch and its five tests.
- These changes on the venue's Windows/Electron computer or physical barcode scanner.
- The new branch in real API + SQL + browser CI. The inherited head has a green prior-branch run, which is not proof for later changes.
- Full Phase 2-5 completion. No final readiness claim.

## Phase 2a: shared dialog foundation

Reviewed and integrated the replacement accessibility patch, not the earlier scanner-timing version. Shared focus hook preserves Escape, traps Tab, contains background focus, associates the first heading, and supports an optional return-focus target. A shared Drawer/DrawerMore is available; screen migration and Drawer browser verification are still pending. Added native `summary` elements to the focusable set so the More control will be keyboard reachable.

Verification after this task: tsc exit 0; eslint exit 0 with 12 warnings; 37/37 tests; next build exit 0. Production Next.js and Chrome at 1366x768, using explicit mocked API fixtures only: heading association, 16 Tab presses contained, attempted programmatic background focus redirected, scanner-like digit typing did not reach the background input, Escape closes, focus returns to the opener. Screenshot inspected: `calm-dialog-fixture.png`. This is NOT a real API/SQL, physical scanner, or Windows/Electron check. No printable-key interception or scanner timing thresholds were added.

## Phase 2d/f: Cairo preference and reconciliation decision

- Reconciliation behavior was already correct. Added the owner's explicitly requested decision comment only; no condition changed.
- Admin display preferences now ignore old timezone values and always use Africa/Cairo. UTC selection removed; saving removes the obsolete stored timezone. Intl day-boundary code unchanged.
- All four commands rerun after each task: tsc clean, eslint 12 warnings, 37/37 tests, production build OK.
- Chrome at 1366x768 with mocked API fixtures: seeded an old UTC local preference, confirmed UTC is no longer offered and Cairo is displayed, saved preferences and confirmed the old storage value is cleared. Compared against exact prior-branch head 39f0cb2 at the same viewport, fixture data, and light theme. The before version shows the UTC selector; after version shows fixed Cairo text. Screenshots are fixture-only, not real SQL data.
- Dialog side-by-side comparison against 39f0cb2 confirms no intended visual change. Existing Tab/Escape/return-to-opener behavior also passes on the before version; the change is shared implementation, heading association and optional return-focus support, not a newly invented keyboard fix.

## Phase 2e: unknown server-error details, first integration

Current baseline already translated known rules and used generic Arabic fallback for unknown messages. It did NOT show raw English alone. Added a typed diagnostic error retaining raw text separately, with the same Arabic main message and an opt-in native تفاصيل disclosure. React renders diagnostic text literally, not as HTML. Auth flow branches and translations are unchanged.

Connected shared useLoad/Status and its unreserved admin consumers (sessions, sales, products, reports, settings, shifts, users, audit, debts, supplier payments, profit). Remaining custom/mutation error-state consumers and reserved suppliers/attendance/POS still need migration after money integration. This is not universal completion.

Verification: tsc clean, eslint 12 warnings, 39/39 tests, production build OK. Chrome fixture test: unknown 500 gives calm Arabic main text, raw text hidden initially, details opens on click, script-looking message displayed literally. Before/after captured at 1366x768 against 39f0cb2 with identical failure fixture. Real backend failures, all custom mutation errors, and Electron remain NOT VERIFIED.

## Phase 2b/c: money review and browser fixtures

Reviewed the replacement money patch, rejected the first version's silent unavailable-line removal and overly broad mismatch wording. Accepted report piaster sums and fixed-two-decimal supplier CSV serialization with raw CSV tests. POS now refetches prices before checkout; a changed price updates the visible cart and requires another confirmation. Unavailable products remain explicit cart rows and payment is blocked until they are removed. Reload failure aborts checkout. Existing idempotency key behavior is retained; no automatic mutation retry added. Guarded cart/session changes while payment is in flight.

After sale, the authoritative server invoice total is shown. Plain non-session/non-discount sale compares full `sale.total`; session/discount scenarios compare only gross product line totals, clearly labelled. Full advance session/discount total remains dependent on separately reviewed server quote integration. No backend work merged.

Rounding tests cover current whole-EGP product prices and integer POS quantities, two-decimal report money, negative report adjustments and CSV serialization. A future unsupported third-decimal half-piaster representation limitation is pinned explicitly; no claim of universal decimal equivalence.

After each c and b task: tsc clean, eslint 12 warnings; tests 51/51 after c and 54/54 after b; production build OK. Real Chrome at 1366x768 with MOCKED API fixtures passed six scenarios: changed-price first click sends zero checkouts and second sends one; unavailable item stays visible and blocks checkout until removed; price reload failure sends zero; ordinary checkout shows receipt without mismatch; plain invoice mismatch warns; session mismatch explicitly says products-only. Inspected repricing, unavailable-row and scoped-mismatch screenshots. Comparison uses the same price-change response script and user click on exact baseline 39f0cb2, which proceeds directly, versus new branch, which stops for review. This is not API+SQL, concurrency, Windows, physical scanner, or real payment verification.

## Phase 3, first screen: admin Devices

Device rows now show name, state and one hourly-rate number with a details action. Existing rate editing lives in shared Drawer; secondary category/info is under عرض المزيد. Add-device form is collapsed behind the screen's main action. Existing direct detail route kept for link compatibility; no new page, data fetch, field or endpoint introduced. Running/available use green, attention states amber, unavailable red, always with text.

Browser testing found the first Drawer rendered beneath the admin sidebar due to stacking context. Corrected by rendering into document.body and placing below the confirmation overlay. Existing save confirmation remains above Drawer. Added proper shared Button for rate save. Checks passed with mocked API in Chrome at 1366x768 and 1920x1080, light and dark: More expands, 15 Tabs stay inside, save opens the existing confirmation, cancel returns to Drawer, Escape closes Drawer, focus returns to its details button. Inspected actual screenshots, including light/dark Drawer and both desktop sizes. No real rate mutation was submitted.

All four commands after the final edit: tsc clean; eslint 12 warnings; 54/54 tests; build OK. NOT VERIFIED: real API/SQL create/save, real Electron, hardware scanner, nested arbitrary dialog stacks. Phase 3 is not complete; sessions and the rest remain.

POS copy review: successful price revalidation now shows amber attention text 'راجع تغييرات السلة', not an error/connection-failure heading. Real reload failures remain separate. Six mocked browser scenarios and all four commands rerun after correction.

## Phase 3: admin Sessions summary list

Replaced the eight-column summary table with name/status/one value and an accessible Details Drawer. Existing current-device name identifies active rows; when no current device is returned, the existing start timestamp identifies the session. The number is the returned invoice total when present, otherwise the completed duration. No duration or money calculation changed. Start/end, invoice reference and total, duration and device are in the Drawer; segment count and existing route to segments/pauses are under More. Preserved existing invoice links. No new field, endpoint or list data load was added. Existing full-detail routes are retained, not newly created. Full segment/pause detail has NOT yet moved into the Drawer, since that data is not in the list response. This limitation remains rather than quietly introducing a list fetch.

Final checks after edits: tsc exit 0; eslint exit 0 with the same 12 warnings; 54/54 tests; next build exit 0. Browser fixtures at 1366x768 and 1920x1080, plus dark 1366x768: Drawer More, 15 Tab presses contained, Escape, opener focus return, completed duration/invoice preservation, empty filter state, and no session-detail API request while opening the summary Drawer. Existing background outage-review loads were distinguished from detail requests. Inspected before/after against fixed 39f0cb2 using the same fixtures, viewport and Cairo preference. Initial nullable invoice-number type error found during checks was fixed and all four checks rerun. No real API/SQL, Electron or scanner check. No mutation submitted; branch remains local and unpushed.

## Phase 3: admin Sales summaries

Invoice rows now show invoice number, text status, returned total, and Details. Drawer exposes existing time/cashier/paid/refund fields; More contains subtotal, discount and invoice lines. Verified by reading the current backend list DTO mapping and repository includes that those fields and items are already returned by the existing list; no new fetch was added. Existing audited print/debt-detail route remains available under More. Printing itself was not changed or invoked. No money arithmetic changed.

All four checks after task: tsc 0 errors; eslint same 12 warnings/0 errors; 54/54 tests; production build OK. Chrome mocked fixtures passed at 1366x768, 1920x1080 and dark 1366x768: open Drawer, More, invoice lines and cashier, 15 Tab presses contained, Escape, restored opener focus, refunded amount, filter empty state, preserved print route, zero detail or mutation requests. Inspected pixels of list and expanded Drawer in light/dark and 1920 list. Matched comparison against fixed 39f0cb2 uses same fixture and Cairo preference. NOT VERIFIED: real API/SQL values, actual printing, real refunds, Electron, barcode scanner. Staff history and other screens remain pending; Phase 3 is not complete.

## Phase 3: staff mixed activity history

Kept the existing latest-20 mixed sales/session loads and ordering. Rows show title, text status and time; long item/session descriptions move under More in the shared Drawer. Did not start exposing sale totals that this staff view previously kept hidden. Replaced misleading non-refund-equals-paid mapping with explicit known invoice status labels and unknown fallback; green/amber/red badges replace muted status. Tidy Empty state. Other staff screens remain unchanged in this task.

All four checks: tsc 0 errors; eslint same 12 warnings; 54/54 tests; build OK. Chrome mocked fixtures passed at 1366x768, 1920x1080 and dark 1366x768: sale and completed-session Details/More, 15 Tabs stay inside, Escape closes, opener focus returns. Actual list and Drawer screenshots inspected, matched before/after against 39f0cb2. No real API/SQL, scanner, Electron or mutation verified. Existing browser-local date grouping remains unchanged, not presented as a Cairo timezone fix for staff history.

## Phase 3: staff invoice controls

Invoice panel rows show number, text status and time (existing Admin-only total remains Admin-only). Existing print control moves into Drawer, refund controls stay Admin-only under More, and success/error feedback stays visible inside the active Drawer. No mutation handler or money computation changed. Removed the row's hard-coded inline layout. Added loaded item descriptions/quantities under More from existing ApiSale items, without a new request.

All four commands: tsc 0 errors; eslint 12 warnings; 54/54 tests; build OK. Chrome mocked Staff fixtures at both desktop sizes and dark 1366x768: Drawer/More, 15 Tabs, Escape/focus return, no refund control for Staff, mocked audited-print response reaches existing InvoiceSheet and calls a stubbed window.print. Real print dialog/hardware/backend audit NOT VERIFIED. Existing print stylesheet hides the portal Drawer. Actual pixels inspected. Admin-only refund branch remains code-reviewed, not browser-executed in this panel (the staff gate sends Admin to admin pages); no actual refund performed. Real API/SQL/Electron/scanner remain NOT VERIFIED.

## Phase 3: admin Products

Product rows show name/status/sale price and Details. Add-product form starts collapsed behind the screen action. Drawer preserves stock, cost, profit, margin, staff price, barcode/category, existing price/staff-price/enable controls and on-demand movements. Profit/margin formulas are unchanged; old hard-coded loss/form-error colors now use the red variable. No speculative stock threshold field remains: compiler caught an unavailable minStock property during development, removed before final checks. Same list load and on-demand movements request, no new API contract. Error/success messages are inside the active Drawer. Movement results are scoped to the selected product to prevent late responses showing another product's rows.

Final all-four checks: tsc 0 errors; eslint same 12 warnings; 54/54 tests; build OK. Chrome mocked fixtures at both desktop sizes and dark 1366x768 passed details/More, unchanged profit display, existing price confirmation/cancel, on-demand movement display, 15 Tabs contained, Escape/return focus and add-form toggle; zero mutations sent. Initial baseline fixture selector matched a hidden category option; corrected to the visible product and reran baseline. Inspected actual summary and Drawer screenshots. Matched fixed 39f0cb2 comparison at same viewport/data, baseline add form remains open as its default. Real create, price/save, staff price, enable/disable, SQL, Electron and scanner NOT VERIFIED.

## Phase 3: admin Inventory receipts

Receipt rows show supplier, status and total with Details. Drawer shows time and existing approve/reject controls; invoice reference, rejection reason and loaded item lines are under More. Reject keeps ReverseCash default, reason requirement, current-shift lookup and both confirmations unchanged. Feedback is shown in the Drawer. Shared field CSS no longer stretches radios/checkboxes (found in pixel inspection, fixed, rechecked; it also covers the Admin invoice refund checkbox).

All four checks: tsc 0; eslint 12 warnings/0 errors; 54/54 tests; build OK. Mocked Chrome at both desktop sizes and dark: Drawer/More, approve confirm/cancel, reject confirm/cancel with default cash return, 15 Tabs, Escape/focus return, zero mutations. Real approve/reject, cash movement and SQL NOT VERIFIED.

## Phase 5: POS function-key shortcuts and hints (staff-pos)

F2 focuses and selects the product search, F9 moves focus to the sale confirm button when it is enabled (it does NOT sell; the sale still needs Enter/click), Escape clears and blurs the search only while the search is focused. Function keys only, so barcode typing and Enter-to-add are untouched. Any open `aria-modal` dialog or `dialog[open]` disables all three, and modified or repeated keys are ignored (`lib/pos-shortcuts.ts`, 4 new unit tests). A one-line hint under the page title lists the keys. No payment, price or total logic changed.

Checks: tsc 0; eslint 0 warnings (after the lint cleanup 7d20f52, previously 12); 58/58 tests (4 new); build OK. Mocked Chrome at 1366x768: F2/F9/Escape, barcode Enter still adds, F9 ignored while confirm is disabled, zero checkout requests. NOT VERIFIED: 1920x1080 and dark for the hint line, the modal guard in a browser (unit-tested only), real keyboards/scanners, Electron, a real sale. Open decision for the user: F9 only focuses confirm instead of selling, to avoid an accidental money action.

## Lint cleanup

Commit 7d20f52 removed ten unused lucide imports (staff-dashboard), an unused type import (ui/card) and stabilized admin-attendance `staffRows` with useMemo. Verified in a clean worktree: all four checks, plus mocked Chrome: changing the day and staff filter issues new attendance requests and refreshes rows and totals, zero mutations.

## Phase 4: admin Overview

Kept the four KPI cards (today revenue, invoices, active sessions, open shifts), the revenue chart and every calculation. Added a visible "التفاصيل ←" label inside each KPI's existing link (no nested control; destinations unchanged: sales, sales, sessions, shifts). Attention panel shows pending receipts, pending pricing, and low-stock / cash-difference counts, plus the latest 4 alerts. Top sellers, active devices, low-stock list and cash differences moved under a collapsed native details "المزيد من التفاصيل". No extra loads or mutations. Overview was built by a separate worker from checkpoint 634a309 and integrated here.

Checks at combined HEAD: tsc 0; eslint 0 warnings; 58/58 tests; build OK. Mocked Chrome at 1366x768 and 1920x1080: four details links, navigation to sessions, collapsed More, zero mutations. NOT VERIFIED: dark mode, real API data, alert rows with real alerts, Electron.

## Phase 5: loading skeletons (shared Status)

`Status` (admin-common) keeps the "جارٍ التحميل…" text and aria-live and adds three decorative skeleton bars (aria-hidden, shimmer disabled under prefers-reduced-motion). Every admin screen using `Status` gets it. No data or timing change. Checks: tsc 0; eslint 0; 58/58; build OK. Mocked Chrome 1366x768 with a delayed attendance request: before/after loading state compared. NOT VERIFIED: screens that do not use `Status` (custom loading text, e.g. POS "جاري تحميل المنتجات…", staff screens), dark/1920 for skeletons.

## Phase 5: success toasts (first consumer: admin Expenses)

New `components/toast.tsx` (`ToastProvider` in the root layout, `useToast().success(text)`): non-blocking, role=status aria-live=polite, at most 3 shown, auto-dismiss after 6 seconds, manual close button, bottom-left on RTL desktop. No actions and no Undo. It is called only after the awaited request succeeded. Admin Expenses `run()` (expense, consumption, salary, reversal) now toasts success instead of an inline alert that sat at the top of a long page, and its failure alert now carries collapsed `ErrorDetails` (raw server text, rendered as text). Checks: tsc 0; eslint 0; 58/58; build OK. Mocked Chrome 1366x768: salary save toasts once, close button works, failure shows alert plus collapsed raw details with HTML kept literal, no toast on failure, exactly one PUT each. Extra mocked Chrome checks: success followed by a failing reload keeps the success toast, sends exactly one PUT (no retry) and shows only the load error alert, not a mutation failure; four quick saves show at most 3 toasts and all are gone about 6 seconds after the last; all four modes also pass at 1920x1080 and dark 1366x768 (dark toast inspected). NOT VERIFIED: toast on any other screen (not wired yet), real API, hover/focus pause (not implemented), screen reader announcement, Electron.

## Phase 5: toasts and raw error details for Products and Inventory receipts

Admin Products and Inventory receipt actions (`run()` in admin-products.tsx) now toast after the awaited request succeeds instead of an inline status line, and failures show the alert plus collapsed `ErrorDetails`. No money, price or approval logic changed. Checks: tsc 0; eslint 0; 58/58; build OK. Existing Products and Inventory fixtures still pass. New mocked Chrome check (inventory-toast-check): approving a receipt toasts "تم اعتماد الاستلام." with exactly one POST; a 500 on approve shows the alert plus collapsed raw text and no toast, one POST. NOT VERIFIED: Products add/price/enable success toasts in a browser (same code path, not exercised), reject success toast, dark/1920, real API.

## Phase 5: Devices toast, raw details and drawer-visible failure

Device create and rate saves toast on verified success. Failures now show inside the open Drawer with collapsed raw `ErrorDetails`; before this fix a failed rate save showed its alert at page level behind the Drawer overlay (a defect from my earlier Drawer conversion, found by this check). The page-level alert still shows load errors and failures outside the Drawer. Checks: tsc 0; eslint 0; 58/58; build OK; existing Devices fixture passes. Mocked Chrome: rate save toasts "تم حفظ أسعار «جهاز 1» في النظام." with one PUT; a 500 shows the alert and raw details inside the Drawer, no toast, one PUT. NOT VERIFIED: device create (add form) success/failure in a browser, dark/1920, real API.

## Phase 5: toasts and raw details for Users and Settings

Admin Users (create staff, reset password, activate/deactivate) and Settings actions toast after the awaited request succeeds and show failures with collapsed raw `ErrorDetails`. Passwords are never put in toasts or storage. Checks: tsc 0; eslint 0; 58/58; build OK; existing Settings fixture passes. Mocked Chrome (Users): create staff toasts with one POST; a 500 shows the alert and collapsed raw text, no toast, form values kept for retry; no password found in local/session storage. NOT VERIFIED: password reset and activate/deactivate in a browser, Settings mutations in a browser (code path only), dark/1920, real API.

## Phase 5: toasts and raw details for Tasks

Admin Tasks (assign, cancel) toast after verified success; failures show the alert with collapsed raw `ErrorDetails`. Checks: tsc 0; eslint 0; 58/58; build OK. Mocked Chrome: assigning a task toasts "تم تكليف الموظف بالمهمة." with one POST; a 500 shows alert plus collapsed raw text, no toast, one POST. NOT VERIFIED: cancel task in a browser, dark/1920, real API.

## Phase 5: toast and raw details for Debts

`admin-debts.tsx`: a recorded debt payment now shows a toast after the API succeeds; the inline `debt-ok` paragraph is removed (no e2e spec references it; `zz13-debt.spec.ts` is API-only). A failure renders inside the open debt panel with collapsed raw details. Idempotency key handling and amount validation are unchanged. Evidence (mocked Chrome, not real API): success shows one POST with amount 25 and an idempotency key, one toast; a 500 shows the alert in the panel, no toast, one POST. NOT VERIFIED: dark/1920, real API, e2e. Known risk: existing Playwright specs assert inline success text on other converted screens (aaa-business-day, zz-expenses, sale, users); e2e has not been run, no spec was changed.

## Phase 5: toast and raw details for staff drawer withdrawals

`staff-drawer-withdrawals.tsx`: advance and venue purchase now toast after the API succeeds; the inline status line is gone and failures keep the alert in the section with collapsed raw details. Amount parsing, note rule and idempotency key are unchanged. Evidence (mocked Chrome via the staff "شيفتي" tab, not real API): one POST to `/cash/expenses`, one toast; a 500 shows the alert with raw text, no toast. No e2e spec references the old text. NOT VERIFIED: the advance path in the browser, dark/1920, real API.

## Phase 5: toast and raw details for outage review

`admin-outage-review.tsx`: approving an outage session toasts after the API succeeds (total shown is the API's `totalAmount`, unchanged); the inline success alert is removed. Failures stay in the review section with collapsed raw details, also for the acknowledge action. Reason and end-time validation unchanged. Evidence (mocked Chrome, not real API): one POST with end shift, actual end and reason, one toast; a 500 shows the alert with raw text, no toast. No e2e spec references this component text. NOT VERIFIED: acknowledge path in the browser, dark/1920, real API.

## Phase 5: toast and raw details for the invoices panel refund

`invoices-panel.tsx`: a refund toasts after `refundSale` succeeds; the inline success alert and its state are removed. Errors (refund and reprint) keep the alert inside the Drawer (or above the list when no Drawer is open) with collapsed raw details. Reason rule, confirm dialog and return-to-stock default are unchanged. NOT VERIFIED in a browser: this panel only renders `isAdmin` inside the staff dashboard, and `staff-gate.tsx` redirects Admin users to `/admin` (it shows the panel only when that redirect is stuck), so the refund path cannot be reached with a normal mocked login. Evidence is the four checks and code reading only. `admin-sales.tsx` `printMsg` is the server's original/copy label rather than a success confirmation, so it stays inline.

## Phase 5: toast and raw details for staff stock intake

`staff-intake.tsx`: new product, receipt registration and correction now toast after the API succeeds (the text, including the receipt status the server returned, is unchanged); the inline success alert is removed. Errors keep the alert with collapsed raw details. All validation, the cost-versus-price warning and the receipt idempotency key are unchanged. Evidence (mocked Chrome, not real API): one POST with shift, invoice reference, items and an idempotency key, one toast showing the server status "بانتظار موافقة الأدمن"; a 500 shows the alert with raw text, no toast, one POST. NOT VERIFIED: new-product and correction paths in the browser, dark/1920, real API. Risk: `e2e/tests/stock-intake.spec.ts:24` and `sale.spec.ts:56/72` assert the old success text (`getByText(/تمت إضافة المنتج/)`, `getByRole('status')`); the toast contains the same text and is the only status region, but it disappears after 6 s and e2e has NOT been run. No spec was changed.

## Phase 5: toast and raw details for supplier payments

`admin-supplier-payments.tsx`: recording and reversing a supplier payment toast after the API succeeds (the balance after payment in the text is the API's `supplierBalanceAfter`); the inline status line is removed. Errors keep the alert with collapsed raw details. Amount validation and the per-attempt idempotency key (`withAttemptKey`) are unchanged. Evidence (mocked Chrome, not real API): one POST {supplier, amount 50, source Drawer, idempotency key}, one toast; a 500 shows the alert with raw text, no toast, one POST. NOT VERIFIED: reversal path in the browser, dark/1920, real API. No e2e spec asserts the old text.

## Phase 6: raw details for suppliers export errors

`admin-suppliers.tsx`: the two CSV export failure alerts now include collapsed raw details (`ErrorDetails`, `rawErrorDetails`). No behaviour change otherwise. NOT VERIFIED in a browser (the list and the export use the same endpoint, so a mocked failure cannot isolate the export); evidence is the four checks only.

## Phase 6: raw details for business day, session controls and staff tasks errors

`admin-business-day.tsx`, `staff-session-controls.tsx` (alert is inside the dialog) and `staff-tasks.tsx`: failure alerts now include collapsed raw details; details are cleared on each retry. No success message existed on these screens, so no toast. Evidence: four checks; mocked Chrome for the business-day open failure only (one POST, 500, alert with raw text). NOT VERIFIED in a browser: session controls and staff tasks failure paths, dark/1920, real API. `admin-shifts` and `admin-attendance` contain no mutation messages, so nothing to wire.

## Phase 4: calm Debts list with Drawer

`admin-debts.tsx`: the 9-column table is now calm rows (customer and invoice number, remaining amount, status badge, "تفاصيل وسداد"). The payment form, debt amount, paid amount, cashier, date and payment history moved into the shared `Drawer` (the old inline panel below the table is gone, so the form no longer sits below the fold). Calculations, the over-remaining validation, idempotency key handling, the "money goes into the open shift drawer" text and the `debt-row` / `debt-detail` / `debt-total` test ids are unchanged. Information removed from the list view: cashier, date, debt amount and paid amount (now in the Drawer only). Images: `/downloads/calm-debts-{1366,1920}-{list,detail}-comparison.png`, before (baseline 39f0cb2) on the left, after on the right, same mocked data (3 debts: partial, open, settled), same viewport. Evidence is mocked Chrome with all API data faked; not real API. Re-ran the debt toast and failure checks after the redesign: success toast, one POST; 500 shows the alert inside the Drawer with raw details, no toast. NOT VERIFIED: dark mode, keyboard focus return after closing the Drawer on this screen, a debt with many payments, real API.

## Final verification (clean worktree at 4d990f0)

Run in a fresh `git worktree` at 4d990f0 (docs-only commits after the last code commit 4a03699; code identical), local only, nothing pushed:

| Check | Actual baseline 39f0cb2 | Final (4d990f0) |
| --- | --- | --- |
| `npx tsc --noEmit` | 0 errors | 0 errors |
| `npx eslint .` | 12 warnings | 0 warnings, exit 0 |
| `node --experimental-strip-types --test tests/*.test.mts` | 34/34 | 58/58 (24 new tests, no existing test changed) |
| `npx next build` | OK | OK |

Branch `feature/frontend-calm-ui` is 37 commits ahead of 39f0cb2: 51 files, 1161 insertions, 332 deletions. No file under backend, desktop, deploy, e2e, package manifests or lockfiles changed.
NOT RUN / NOT VERIFIED: the Playwright e2e suite, real API and SQL Server, CI on this branch (earlier green CI exists only for the old baseline), the supplied resilience patch (never received; auth untouched), dark mode and 1920 on most screens, and every screenshot is from mocked API data in local Chrome, not seeded data.

## Decision: analytic and money-comparison screens stay as tables

`admin-shifts` (shifts and cash reconciliation, one component with two modes, plus the per-employee hours table and the shift detail page), supplier balances, reports, profit, audit and attendance are intentionally NOT converted to calm rows with a Drawer. Reason: the owner scans them across rows (opening, expected, counted, difference, match; per-supplier balances; totals), and hiding those columns behind a Drawer works against their purpose. They also carry test ids and e2e assertions (`cash-difference`, `cash-match`, `shift-duration`, `staff-hours-total`) and money calculations that must not change. Recommendation was made by this work and agreed by the parent; the user can veto, nothing is pushed.

## Remaining-work inventory (updated after the toast batch)

Intentionally left as tables (see decision above): admin-shifts and cash reconciliation, admin-suppliers and admin-supplier-payments balances, admin-audit, admin-reports, admin-profit, admin-attendance. Not redesigned and not decided: admin-business-day card, staff-shift, staff-tasks, staff-session-controls, staff-dashboard home. (Debts, Users, Tasks, outage review, staff intake and withdrawals are functionally converted for toasts but their layouts are not redesigned.)
Success toasts wired: Expenses, Products, Inventory receipts, Devices, Users, Settings, Tasks, Debts, staff withdrawals, outage review, invoices refund, staff intake, supplier payments. Deliberately left inline: POS sale confirmation (`staff-pos.tsx`, persistent receipt bar with invoice number plus the printable InvoiceSheet that e2e asserts as "تم البيع"; a 6 s toast would drop the cashier's confirmation) and admin-sales `printMsg` (original/copy label). Not yet checked for inline messages: admin-business-day, staff-session-controls, staff-tasks, admin-shifts, admin-attendance.
Unknown-error details (`ErrorDetails`) still missing in: admin-intake-report, admin-login, staff-shift, POS catch blocks, load-time `.catch` in staff-intake.
Skeletons: only `Status` users; custom loaders remain text-only.
Quick jump (optional): not started.
Resilience patch (ghost-frontend-resilience.patch and test): never received; auth untouched.
Backend-needed list: see the earlier section; full sessions segments and pauses still missing from list data.
NOT VERIFIED across the toast batch: any Playwright e2e (specs assert old inline text in aaa-business-day, zz-expenses, sale, users, stock-intake; none edited, none run against the toast), real API and SQL Server, dark and 1920 for most screens, and the invoices-panel refund in a browser (unreachable via mocked admin login).
