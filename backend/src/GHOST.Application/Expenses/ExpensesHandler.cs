using GHOST.Application.Abstractions.Persistence;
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
    int CoveredMonths = 1);

public sealed record ReverseExpenseEntryCommand(Guid ActorUserId, Guid ExpenseId, string? Reason);

public sealed record SetSalaryCommand(Guid ActorUserId, Guid StaffUserId, decimal MonthlyAmount, DateOnly EffectiveFrom);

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
    private readonly GHOST.Application.Abstractions.Auditing.IAuditTrail? _audit;
    private readonly GHOST.Application.Cash.TreasuryHandler? _treasury;

    public ExpensesHandler(IMoneyLedgerRepository ledger, IShiftRepository shifts, IUnitOfWork unitOfWork, GHOST.Application.Abstractions.Auditing.IAuditTrail? audit = null, GHOST.Application.Cash.TreasuryHandler? treasury = null)
    {
        _ledger = ledger;
        _shifts = shifts;
        _unitOfWork = unitOfWork;
        _audit = audit;
        _treasury = treasury;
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
                command.PaidAt == default ? GhostClock.UtcNow : command.PaidAt,
                command.Source,
                command.ActorUserId,
                shiftId: shift?.Id,
                staffUserId: command.StaffUserId,
                note: command.Note,
                idempotencyKey: command.IdempotencyKey,
                coveredMonths: command.CoveredMonths);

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
        }
        catch (BusinessRuleValidationException ex)
        {
            return Result<ExpenseEntrySnapshot>.Failure(ex.Message);
        }

        _audit?.Record(command.ActorUserId, "Expense.Recorded", "ExpenseEntry", entry.Id.ToString(),
            System.Text.Json.JsonSerializer.Serialize(new { entry.Category, entry.Amount, source = entry.Source.ToString(), entry.ShiftId, entry.StaffUserId }));
        await _ledger.AddExpenseAsync(entry, cancellationToken);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return Result<ExpenseEntrySnapshot>.Success(
            new ExpenseEntrySnapshot(entry.Id, entry.Category, entry.Amount, entry.Source.ToString(), entry.ShiftId, cashId));
    }

    public async Task<Result<ExpenseEntrySnapshot>> ReverseAsync(
        ReverseExpenseEntryCommand command,
        CancellationToken cancellationToken = default)
    {
        var original = await _ledger.GetExpenseAsync(command.ExpenseId, cancellationToken);
        if (original is null)
            return Result<ExpenseEntrySnapshot>.Failure("Expense not found.");
        if (original.IsReversal)
            return Result<ExpenseEntrySnapshot>.Failure("A reversal cannot itself be reversed.");
        if (await _ledger.ExpenseAlreadyReversedAsync(original.Id, cancellationToken))
            return Result<ExpenseEntrySnapshot>.Failure("This expense is already reversed.");

        Shift? shift = null;
        Guid? cashId = null;
        if (original.CashTransactionId is not null)
        {
            shift = original.ShiftId is { } shiftId ? await _shifts.GetWithCashAsync(shiftId, cancellationToken) : null;
            if (shift is null || shift.Status != ShiftStatus.Open)
            {
                var open = await _shifts.GetOpenShiftsWithCashAsync(cancellationToken);
                if (open.Count != 1)
                    return Result<ExpenseEntrySnapshot>.Failure(
                        "The drawer that paid this is closed and there is no single open shift to take the money back into.");
                shift = open[0];
            }

            var movement = shift.RecordCash(
                CashTransactionType.Adjustment,
                CashDirection.In,
                original.Amount,
                command.ActorUserId,
                reason: command.Reason ?? "عكس مصروف",
                category: original.Category,
                beneficiaryUserId: original.StaffUserId,
                sourceType: nameof(ExpenseEntry),
                sourceId: original.Id,
                idempotencyKey: $"expense-entry-reversal:{original.Id}");
            cashId = movement.Id;
        }

        var reversal = ExpenseEntry.Reverse(original, command.ActorUserId, command.Reason, cashId);
        await _ledger.AddExpenseAsync(reversal, cancellationToken);
        try
        {
            await _unitOfWork.SaveChangesAsync(cancellationToken);
        }
        catch (GHOST.Application.Common.Exceptions.PersistenceConflictException)
        {
            return Result<ExpenseEntrySnapshot>.Failure("This entry is already reversed.");
        }

        return Result<ExpenseEntrySnapshot>.Success(
            new ExpenseEntrySnapshot(reversal.Id, reversal.Category, reversal.Amount, reversal.Source.ToString(), reversal.ShiftId, cashId));
    }

    public async Task<Result<Guid>> SetSalaryAsync(SetSalaryCommand command, CancellationToken cancellationToken = default)
    {
        if (!await _ledger.StaffExistsAsync(command.StaffUserId, cancellationToken))
            return Result<Guid>.Failure("Staff member not found.");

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
