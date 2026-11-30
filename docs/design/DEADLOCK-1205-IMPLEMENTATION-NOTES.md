# Deadlock 1205: implementation notes (D1)

Implements docs/design/DEADLOCK-1205-DESIGN-AR.md for Sale checkout (SC04, SC05) and StockReceipt create (SC10).
No database setting is changed (RCSI stays off). No generic EnableRetryOnFailure. No migration.

## What the code does
- `IWriteTransaction` / `SqlWriteTransaction`: one explicit READ COMMITTED transaction per attempt. Lock order: application lock on the idempotency key (10 s timeout), UPDLOCK on the Shift row, UPDLOCK on each Product row in ascending Id (one statement per row).
- After the key lock the idempotency key is checked again. A duplicate that waited gets the original invoice/receipt and writes nothing.
- `sp_getapplock` results: 0/1 granted, -1 timeout (nothing written, client asked to resend with the same key), -3 deadlock victim (retryable), anything else is an error.
- `DeadlockRetry`: SQL 1205 only (also inside DbUpdateException), max 3 attempts, 50-200 ms jitter. Wraps the WHOLE operation. Production runner (`DeadlockRetryRunner`) gives every attempt its own DI scope, so a new DbContext, transaction and handler, with the same key. Each retry is logged and written to AuditLogs (`Deadlock.Retried`) in its own save. After the last attempt: HTTP 409 with a clear message; the original exception is kept as InnerException.
- Commit lost after success: the next request with the same key finds the committed record (key check inside every attempt). Connection errors are not retried.
- A number taken from the invoice sequence by a failed attempt stays a gap and is recorded as an unused number.
- The unique indexes stay as the last line of defence.

## Not covered by this change
CloseShift, Stocktake, Refund, StockReceipt Approve/Reject, shift cash movements and session paths keep their current locking. Lock-key collation: the key is trimmed and upper-cased before hashing; keys that are equal for the database collation but differ in other ways (accents, width) would take different locks and then fall back to the unique index and the retry.
