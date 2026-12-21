using GHOST.Application.Abstractions.Persistence;
using GHOST.Application.Payables;
using GHOST.Application.Common.Result;
using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Domain.Exceptions;
using GHOST.Domain.Common;

namespace GHOST.Application.Expenses;

public sealed record RecordExpenseEntryCommand(
    Guid ActorUserId,
    string Category,
    decimal Amount,
    DateTimeOffset PaidAt,
    MoneySource Source,
    Guid? StaffUserId,
    string? Note,
    string? IdempotencyKey,
    int CoveredMonths = 1,
    bool OverApprovedAcknowledged = false,
    DateOnly? SalaryMonth = null);

/// <summary>
/// The payroll policy (owner, 12 Dec 2026): paying more than what is left of the approved amount is allowed, but only after
/// the admin confirms a warning. The server cannot see the dialog, so the flag is his confirmation and the audit row names
/// him; without the flag the payment is refused and nothing is written.
/// </summary>
public static class SalaryPayPolicy
{
    public const string OverApprovedMessage =
        "The amount is more than what is left of the approved salary. Confirm the warning to record it anyway.";
}

public sealed record ReverseExpenseEntryCommand(Guid ActorUserId, Guid ExpenseId, string? Reason);

public sealed record SetSalaryCommand(Guid ActorUserId, Guid StaffUserId, decimal MonthlyAmount, DateOnly EffectiveFrom, DateOnly? Month = null);

public sealed record ExpenseEntrySnapshot(
    Guid ExpenseId,
    string Category,
    decimal Amount,
    string Source,
    Guid? ShiftId,
    Guid? CashTransactionId);

/// <summary>
/// Expenses of the shop under a named heading, paid from the drawer or from outside it, and the monthly salary of each
/// staff member. Append-only: corrections are reversal rows. Authorization is the caller's job (Admin only).
/// </summary>
public sealed class ExpensesHandler
{
    private readonly IMoneyLedgerRepository _ledger;
    private readonly IShiftRepository _shifts;
    private readonly IUnitOfWork _unitOfWork;
    private readonly GHOST.Application.Abstractions.Auditing.IAuditTrail _audit;
    private readonly GHOST.Application.Cash.TreasuryHandler? _treasury;
    private readonly IAdminPayableStore _payables;

    // The audit trail is required, not optional: a reversal that silently wrote no audit row left the record with no
    // trace of who gave the money back, and nothing failed. The compiler now refuses a handler built without one.
    private readonly IExpenseQueries? _queries;
    // One explicit transaction around the write, and the two locks that keep concurrent writers in a fixed order:
    // the idempotency key first, then the salary month. NoWriteTransaction when no real database is behind the handler.
    private readonly IWriteTransaction _tx;

    public ExpensesHandler(IMoneyLedgerRepository ledger, IShiftRepository shifts, IUnitOfWork unitOfWork, GHOST.Application.Abstractions.Auditing.IAuditTrail audit, IAdminPayableStore payables, GHOST.Application.Cash.TreasuryHandler? treasury = null, IExpenseQueries? queries = null, IWriteTransaction? writeTransaction = null)
    {
        _queries = queries;
        _payables = payables;
        _ledger = ledger;
        _shifts = shifts;
        _unitOfWork = unitOfWork;
        _audit = audit;
        _treasury = treasury;
        _tx = writeTransaction ?? NoWriteTransaction.Instance;
    }

    public async Task<Result<ExpenseEntrySnapshot>> RecordAsync(
        RecordExpenseEntryCommand command,
        CancellationToken cancellationToken = default)
    {
        var category = (command.Category ?? string.Empty).Trim();
        var staffCategory = category is "مرتبات" or "سلف";
        if (staffCategory && command.StaffUserId is null)
            return Result<ExpenseEntrySnapshot>.Failure("A salary or an advance needs a staff member.");
        if (!staffCategory && command.StaffUserId is not null)
            return Result<ExpenseEntrySnapshot>.Failure("Only a salary or an advance can be tied to a staff member.");

        // The instant the money moved, decided once: the salary month and the stored paid date have to be the same moment.
        var paidAt = command.PaidAt == default ? GhostClock.UtcNow : command.PaidAt;

        // Owner, 16 Dec 2026: a salary always carries the venue month it settles. It is never left absent - the month the
        // caller named, or the venue's month of the instant it was paid, which is not the UTC month the browser's ISO
        // string carries (00:30 in Cairo on the 1st is 22:30Z on the last day of the month before it).
        var salaryMonth = category == "مرتبات"
            ? command.SalaryMonth ?? GHOST.Application.Common.VenueClock.MonthOf(paidAt)
            : (DateOnly?)null;

        var key = string.IsNullOrWhiteSpace(command.IdempotencyKey) ? null : command.IdempotencyKey.Trim();

        // Lock order (docs/design/DEADLOCK-1205-DESIGN-AR.md): the idempotency key, then the salary month. Rolled back on
        // every exit that did not commit, so a refused payment writes nothing at all.
        await _tx.BeginAsync(cancellationToken);
        try
        {
            if (key is not null)
            {
                if (_tx.SupportsLocks
                    && await _tx.AcquireKeyLockAsync(IdempotencyLockNames.Expense(command.ActorUserId, key), cancellationToken) == KeyLockResult.TimedOut)
                    return Result<ExpenseEntrySnapshot>.Failure(
                        "Another expense with the same idempotency key is still running. Wait a moment and send the same request again with the same idempotency key.");

                // Same key again returns the row already written instead of recording it twice. Checked AFTER the key lock,
                // so a request that waited for the first one sees its committed row and writes nothing.
                var replay = await _ledger.ExpenseByIdempotencyKeyAsync(command.ActorUserId, key, cancellationToken);
                if (replay is not null)
                    return Result<ExpenseEntrySnapshot>.Success(new ExpenseEntrySnapshot(
                        replay.Id, replay.Category, replay.Amount, replay.Source.ToString(), replay.ShiftId, replay.CashTransactionId));
            }

            // Two payments of the same salary month cannot both read the month's remaining before either writes: the
            // second one waits here, then reads what the first committed, so the guard can refuse it.
            if (_tx.SupportsLocks && salaryMonth is { } lockedMonth && command.StaffUserId is { } paidToStaff
                && await _tx.AcquireKeyLockAsync(IdempotencyLockNames.SalaryMonth(paidToStaff, lockedMonth), cancellationToken) == KeyLockResult.TimedOut)
                return Result<ExpenseEntrySnapshot>.Failure(
                    "Another payment for this salary month is being recorded right now. Wait a moment and send it again.");

            // The treasury pool lock (phase-1 design, 18 Dec 2026): an expense can settle against the pool, and the
            // balance it is checked against is read inside RecordLockedAsync, so the lock goes before that call and after
            // the two key locks. Order: idempotency key, salary month, treasury, shifts, products.
            await using var poolLock = await GHOST.Application.Cash.TreasuryPoolGuard.AcquireAsync(
                _shifts as GHOST.Application.Cash.ITreasuryPoolGuardHost, cancellationToken);
            if (!poolLock.Acquired)
                return Result<ExpenseEntrySnapshot>.Failure(GHOST.Application.Cash.TreasuryPoolGuard.BusyMessage);

            var result = await RecordLockedAsync(command, category, paidAt, salaryMonth, cancellationToken);
            if (result.IsSuccess)
            {
                await _tx.CommitAsync(cancellationToken);
            }
            return result;
        }
        finally
        {
            await _tx.RollbackAsync();
        }
    }

    private async Task<Result<ExpenseEntrySnapshot>> RecordLockedAsync(
        RecordExpenseEntryCommand command,
        string category,
        DateTimeOffset paidAt,
        DateOnly? salaryMonth,
        CancellationToken cancellationToken)
    {

        // Owner, 12 Dec 2026: the admin may pay more than what is left of the approved amount, but the screen warns him
        // first and the payment is recorded only after he confirms. Refused here before anything is written, and the
        // refusal carries no numbers of its own: the screen already has the row it shows.
        // The month this guard reads is the same month the ledger will count the payment against (owner, 16 Dec 2026):
        // it used to derive its own month from the caller's offset while the row kept none at all.
        if (category == "مرتبات" && command.StaffUserId is { } paidTo && _queries is not null && !command.OverApprovedAcknowledged)
        {
            var page = await _queries.GetSalariesAsync(salaryMonth!.Value, cancellationToken);
            var row = page.Items.FirstOrDefault(item => item.StaffUserId == paidTo);
            if (row is not null && command.Amount > row.Remaining)
                return Result<ExpenseEntrySnapshot>.Failure(SalaryPayPolicy.OverApprovedMessage);
        }

        Shift? shift = null;
        if (command.Source == MoneySource.Drawer)
        {
            var open = await _shifts.GetOpenShiftsWithCashAsync(cancellationToken);
            if (open.Count != 1)
                return Result<ExpenseEntrySnapshot>.Failure(
                    "An expense paid from the drawer needs exactly one open shift. Open a shift first, or record it as paid from outside the drawer.");
            shift = open[0];
        }

        if (command.StaffUserId is { } staffId && !await _ledger.StaffExistsAsync(staffId, cancellationToken))
            return Result<ExpenseEntrySnapshot>.Failure("Staff member not found.");

        ExpenseEntry entry;
        Guid? cashId = null;
        try
        {
            entry = ExpenseEntry.Record(
                command.Category,
                command.Amount,
                paidAt,
                command.Source,
                command.ActorUserId,
                shiftId: shift?.Id,
                staffUserId: command.StaffUserId,
                note: command.Note,
                idempotencyKey: command.IdempotencyKey,
                coveredMonths: command.CoveredMonths,
                salaryMonth: salaryMonth);

            if (entry.Source == MoneySource.Treasury)
            {
                if (_treasury is null)
                    return Result<ExpenseEntrySnapshot>.Failure("Treasury payments are not available in this setup.");
                var settlement = await _treasury.SettleAsync(new GHOST.Application.Cash.TreasurySettlementCommand(
                    command.ActorUserId, entry.Amount, $"تسوية: {entry.Category}",
                    CashTransactionType.Expense, entry.Category, entry.StaffUserId,
                    nameof(ExpenseEntry), entry.Id, entry.IdempotencyKey ?? $"expense-entry:{entry.Id}"),
                    cancellationToken);
                if (!settlement.IsSuccess)
                    return Result<ExpenseEntrySnapshot>.Failure(settlement.Error!);
                cashId = settlement.Value!.CashTransactionId;
                if (cashId is { } settleCashId)
                    entry.AttachCashTransaction(settleCashId);
            }
            else if (shift is not null)
            {
                var movement = shift.RecordCash(
                    CashTransactionType.Expense,
                    CashDirection.Out,
                    entry.Amount,
                    command.ActorUserId,
                    reason: entry.Note ?? entry.Category,
                    category: entry.Category,
                    beneficiaryUserId: entry.StaffUserId,
                    sourceType: nameof(ExpenseEntry),
                    sourceId: entry.Id,
                    idempotencyKey: $"expense-entry:{entry.Id}");
                cashId = movement.Id;
                entry.AttachCashTransaction(movement.Id);
            }
            else if (entry.Source == MoneySource.Outside)
            {
                // The venue owes him what his own pocket paid (design 3, 11 Dec 2026). The expense and the payable are
                // written in one save, so an expense paid from outside the drawer can never exist with no record of who
                // is owed for it - the reason it was paid for is the note he typed, or the heading when he typed none.
                await _payables.AddAsync(
                    AdminPayable.Create(
                        entry.Amount,
                        string.IsNullOrWhiteSpace(entry.Note) ? entry.Category : entry.Note!,
                        entry.PaidAt,
                        command.ActorUserId,
                        entry.Id,
                        $"expense:{entry.Id}"),
                    cancellationToken);
            }
        }
        catch (BusinessRuleValidationException ex)
        {
            return Result<ExpenseEntrySnapshot>.Failure(ex.Message);
        }

        _audit.Record(command.ActorUserId, "Expense.Recorded", "ExpenseEntry", entry.Id.ToString(),
            System.Text.Json.JsonSerializer.Serialize(new { entry.Category, entry.Amount, source = entry.Source.ToString(), entry.ShiftId, entry.StaffUserId }));
        // The confirmation the admin gave is part of the record: who confirmed paying past the approved amount, and by how
        // much. It is an audit row only - the payment itself stays an ordinary salary expense, never a debt or an advance.
        if (category == "مرتبات" && command.OverApprovedAcknowledged)
            _audit.Record(command.ActorUserId, "Salary.OverApprovedPaid", "ExpenseEntry", entry.Id.ToString(),
                System.Text.Json.JsonSerializer.Serialize(new
                {
                    entry.Amount,
                    salaryMonth = entry.SalaryMonth?.ToString("yyyy-MM-dd"),
                    entry.StaffUserId,
                    confirmed = true
                }));
        await _ledger.AddExpenseAsync(entry, cancellationToken);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return Result<ExpenseEntrySnapshot>.Success(
            new ExpenseEntrySnapshot(entry.Id, entry.Category, entry.Amount, entry.Source.ToString(), entry.ShiftId, cashId));
    }

    public async Task<Result<ExpenseEntrySnapshot>> ReverseAsync(
        ReverseExpenseEntryCommand command,
        CancellationToken cancellationToken = default)
    {
        // The treasury lock is transaction-owned (owner, 21 Dec 2026): it is taken inside this operation's own
        // transaction and released by the COMMIT or the ROLLBACK at the end of it, never by a hand release. A call made
        // from inside another money operation joins that operation's transaction and commits nothing of its own.
        var ownsTransaction = !_tx.IsOpen;
        Console.WriteLine($"[diag] {nameof(ReverseAsync)} ownsTransaction={ownsTransaction} IsOpen={_tx.IsOpen} tx={_tx.GetType().Name}");
        if (ownsTransaction)
            await _tx.BeginAsync(cancellationToken);
        try
        {
            // A reversal gives money back into the drawer, and it must happen once. The lock is taken before the "already
            // reversed" check, so two reversals of one expense cannot both read "not reversed" and both pay it back.
            await using var poolLock = await GHOST.Application.Cash.TreasuryPoolGuard.AcquireAsync(_shifts as GHOST.Application.Cash.ITreasuryPoolGuardHost, cancellationToken);
            if (!poolLock.Acquired)
                return Result<ExpenseEntrySnapshot>.Failure(GHOST.Application.Cash.TreasuryPoolGuard.BusyMessage);

            var original = await _ledger.GetExpenseAsync(command.ExpenseId, cancellationToken);
            if (original is null)
                return Result<ExpenseEntrySnapshot>.Failure("Expense not found.");
            if (original.IsReversal)
                return Result<ExpenseEntrySnapshot>.Failure("A reversal cannot itself be reversed.");
            if (await _ledger.ExpenseAlreadyReversedAsync(original.Id, cancellationToken))
                return Result<ExpenseEntrySnapshot>.Failure("This expense is already reversed.");

            // Reversing the expense takes the cost off the venue, so the payable it created goes with it - but only while
            // nothing has been repaid. Money already back in his hand cannot be un-paid by reversing the expense, and a
            // payable below zero would be a debt the venue invented, so the whole reversal is refused and writes nothing.
            if (original.Source == MoneySource.Outside
                && await _payables.ForExpenseAsync(original.Id, cancellationToken) is { SettledAmount: > 0 } repaidPayable)
                return Result<ExpenseEntrySnapshot>.Failure(
                    $"The venue already repaid {repaidPayable.SettledAmount:N2} of this expense, so reversing it would leave the payable below zero. Nothing was reversed.");

            // Owner, 8 Dec 2026: the supplier-payment reversal policy applies to expenses. Money that left the drawer comes
            // back into the drawer as its own cash movement, and there must be exactly one open drawer to take it, or the
            // whole reversal is refused before anything is written. An expense paid from the treasury left the drawer too -
            // while a shift was open it rode that drawer, after hours it came off the closed drawer's remainder - so it needs
            // a drawer as well. Only an expense paid from outside the shop (MoneySource.Outside) moves no cash.
            // One reason for the three places that record it. It used to disagree: the expense note carried the expense id,
            // the cash movement said only "عكس مصروف", and the audit row recorded null whenever nobody typed one, so the three
            // records of one reversal told three different stories.
            var reason = string.IsNullOrWhiteSpace(command.Reason) ? $"عكس مصروف {original.Id}" : command.Reason.Trim();

            Shift? shift = null;
            Guid? cashId = null;
            var returnsCash = original.CashTransactionId is not null || original.Source == MoneySource.Treasury;
            if (returnsCash)
            {
                // Owner, 8 Dec 2026, the drawer rule: the shift the cash actually left from gets it back whenever it is still
                // open, even if other shifts are open too. Only when that shift is closed does the single-open-shift rule
                // apply, and then a second open drawer means refusal rather than a guess. An expense with no shift of its own
                // (a treasury payment made after hours) always takes the single-open-shift rule.
                // The paying shift is read directly, not looked for among the open shifts: that list is capped and unordered,
                // so a guard that only worked inside it would stop holding the day a second register exists.
                Shift? payingShift = null;
                if (original.ShiftId is { } payingShiftId)
                {
                    var candidate = await _shifts.GetWithCashAsync(payingShiftId, cancellationToken);
                    if (candidate is { Status: ShiftStatus.Open })
                        payingShift = candidate;
                }

                if (payingShift is not null)
                {
                    shift = payingShift;
                }
                else
                {
                    var open = await _shifts.GetOpenShiftsWithCashAsync(cancellationToken);
                    if (open.Count == 1)
                        shift = open[0];
                    else if (open.Count == 0)
                        return Result<ExpenseEntrySnapshot>.Failure(
                            "No shift is open to take the money back into. Open a shift and reverse this expense again.");
                    else
                        return Result<ExpenseEntrySnapshot>.Failure(
                            original.ShiftId is null
                                ? "This expense has no shift of its own and more than one shift is open, so the money has no single drawer. Close the extra shifts and reverse this expense again."
                                : "The shift that paid this expense is closed and more than one shift is open, so the money has no single drawer. Close the extra shifts and reverse this expense again.");
                }

                var movement = shift.RecordCash(
                    CashTransactionType.Adjustment,
                    CashDirection.In,
                    original.Amount,
                    command.ActorUserId,
                    reason: reason,
                    category: original.Category,
                    beneficiaryUserId: original.StaffUserId,
                    sourceType: nameof(ExpenseEntry),
                    sourceId: original.Id,
                    idempotencyKey: $"expense-entry-reversal:{original.Id}");
                cashId = movement.Id;
            }

            // The reversal row's ShiftId is the drawer the money went into (shift?.Id), not the one that paid: the cash
            // movement, the audit row and this row now name the same shift, and ReversalOfId keeps the link to the original.
            var reversal = ExpenseEntry.Reverse(original, command.ActorUserId, reason, cashId, shift?.Id);
            _audit.Record(command.ActorUserId, "Expense.Reversed", "ExpenseEntry", reversal.Id.ToString(),
                System.Text.Json.JsonSerializer.Serialize(new
                {
                    originalExpenseId = original.Id,
                    originalAmount = original.Amount,
                    reversalAmount = reversal.Amount,
                    cashTransactionId = cashId,
                    drawerShiftId = shift?.Id,
                    reason
                }));
            await _ledger.AddExpenseAsync(reversal, cancellationToken);
            try
            {
                await _unitOfWork.SaveChangesAsync(cancellationToken);
            }
            catch (GHOST.Application.Common.Exceptions.PersistenceConflictException)
            {
                // The save failed, so nothing was written - but the reversal row, its cash movement and the audit row are
                // still tracked as Added on this unit of work, and a later save in the same scope would write them after all.
                // They are detached here so "nothing was written" stays true for as long as the unit of work lives.
                if (_unitOfWork is ITrackedChangeCleanup cleanup)
                    cleanup.DiscardAddedChanges();

                // Two different things land here: a concurrent reversal of this same expense (the unique index on
                // ReversalOfId), and a rowversion clash on the drawer itself, where nothing was written and this expense is
                // still un-reversed. Telling the second case it was "already reversed" sends the person to the wrong place.
                if (await _ledger.ExpenseAlreadyReversedAsync(original.Id, cancellationToken))
                    return Result<ExpenseEntrySnapshot>.Failure("This expense is already reversed.");
                return Result<ExpenseEntrySnapshot>.Failure(
                    "The drawer changed at the same moment this reversal was being saved. Nothing was written; reverse the expense again.");
            }

            // Commits only when this call opened the transaction. A nested call joins the operation above it, and that
            // operation's COMMIT is what releases the locks both of them hold.
            if (ownsTransaction)
                await _tx.CommitAsync(cancellationToken);

            return Result<ExpenseEntrySnapshot>.Success(
                new ExpenseEntrySnapshot(reversal.Id, reversal.Category, reversal.Amount, reversal.Source.ToString(), reversal.ShiftId, cashId));
        }
        finally
        {
            if (ownsTransaction)
                await _tx.RollbackAsync();
        }
    }

    public async Task<Result<Guid>> SetSalaryAsync(SetSalaryCommand command, CancellationToken cancellationToken = default)
    {
        if (!await _ledger.StaffExistsAsync(command.StaffUserId, cancellationToken))
            return Result<Guid>.Failure("Staff member not found.");

        // Owner, 12 Dec 2026: the approved amount is a per-month figure the admin sets. When a month is named the row for
        // that month is written (or corrected) and the standing salary term is left alone, so one month cannot rewrite
        // the months around it.
        if (command.Month is { } month)
        {
            try
            {
                var existing = await _ledger.SalaryMonthAsync(command.StaffUserId, month, cancellationToken);
                if (existing is not null)
                {
                    var before = existing.Change(command.MonthlyAmount);
                    await _unitOfWork.SaveChangesAsync(cancellationToken);
                    _audit.Record(command.ActorUserId, "Salary.MonthChanged", "StaffSalaryMonth", existing.Id.ToString(),
                        System.Text.Json.JsonSerializer.Serialize(new { month = month.ToString("yyyy-MM-dd"), before, after = command.MonthlyAmount }));
                    return Result<Guid>.Success(existing.Id);
                }

                var row = StaffSalaryMonth.Set(command.StaffUserId, month, command.MonthlyAmount, command.ActorUserId);
                await _ledger.AddSalaryMonthAsync(row, cancellationToken);
                await _unitOfWork.SaveChangesAsync(cancellationToken);
                _audit.Record(command.ActorUserId, "Salary.MonthSet", "StaffSalaryMonth", row.Id.ToString(),
                    System.Text.Json.JsonSerializer.Serialize(new { month = month.ToString("yyyy-MM-dd"), approved = command.MonthlyAmount }));
                return Result<Guid>.Success(row.Id);
            }
            catch (BusinessRuleValidationException ex)
            {
                return Result<Guid>.Failure(ex.Message);
            }
        }

        StaffSalaryTerm term;
        try
        {
            term = StaffSalaryTerm.Set(
                command.StaffUserId,
                command.MonthlyAmount,
                command.EffectiveFrom == default ? Common.VenueClock.Today(Domain.Common.GhostClock.UtcNow) : command.EffectiveFrom,
                command.ActorUserId);
        }
        catch (BusinessRuleValidationException ex)
        {
            return Result<Guid>.Failure(ex.Message);
        }

        await _ledger.AddSalaryTermAsync(term, cancellationToken);
        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return Result<Guid>.Success(term.Id);
    }
}
