# Backend dependencies, not implemented in this frontend branch

Checked against baseline `39f0cb2` on 2026-12-01. No backend, desktop, deployment, database, API contract, or browser-test configuration changes are authorized here.

| Item | Why it matters | Current evidence / location | Status |
| --- | --- | --- | --- |
| Server-calculated sale quote and change, `POST /api/sales/quote` | A frontend subtotal cannot certify the final time charge, discounts, and amount due before committing checkout. | Baseline `backend/src/GHOST.API/Controllers/SalesController.cs` exposes checkout at line 48, not quote. The separate `origin/wip/f2-quote` branch has a quote action at lines 59-69. | Existing separate work awaiting review/integration, not absent everywhere. Do not merge backend here. |
| Stable error code in all error responses | Regex matching depends on English wording. The frontend can offer calm Arabic text with opt-in raw details, but cannot manufacture server codes. | `frontend/lib/ghost-api.ts` request error parsing around lines 108-120; `frontend/lib/server-messages.ts` rule list. | Backend follow-up; preserve current response contract. |
| 20-second refresh-token rotation grace window | An ambiguous network response after committed rotation cannot safely be solved by blindly replaying refresh in the frontend. | `frontend/lib/ghost-api.ts` refresh flow around lines 42-72; backend refresh-token service needs a separately reviewed design. | Requested backend follow-up, not changed or verified here. |
| SQL Server deadlock 1205 retry | Retry policy and transaction boundaries belong to the server; replaying financial mutations blindly in the UI is unsafe. | `docs/MORNING-HANDOFF-2026-11-30.md` records intermittent SC04/SC05 deadlocks. Separate `origin/wip/d1-deadlock-1205` exists. | Separate work awaiting review; no claim it is integrated or fixed on this branch. |

These are scope and integration notes, not a claim that a backend feature is absent in every branch. No endpoint has been invented or called by this documentation.
