using GHOST.Application.Abstractions.Persistence;
using GHOST.Application.Common.Exceptions;
using GHOST.Application.Common.Result;
using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Domain.Exceptions;
using GHOST.Domain.Common;

namespace GHOST.Application.Cash;

public enum WithdrawalCategory
{
    Advance = 1,
    Other = 2
}

public sealed record RecordExpenseCommand(
    Guid ShiftId,
    Guid ActorUserId,
    decimal Amount,
    string Category,
    string Reason,
    string? IdempotencyKey);

public sealed record RecordWithdrawalCommand(
    Guid ShiftId,
    Guid ActorUserId,
    decimal Amount,
    WithdrawalCategory Category,
    string Reason,
    Guid? BeneficiaryUserId,
    string? IdempotencyKey,
    /// <summary>
    /// The admin-defined label the money went under (كهربا، إيجار...). Only used for an "other" withdrawal; an advance
    /// keeps its own fixed label because it is tied to the staff member who received it.
    /// </summary>
    string? CategoryName = null);

public sealed record CashMovementSnapshot(
    Guid TransactionId,
    string Type,
    decimal Amount,
    decimal ExpectedCashAfter);

/// <summary>One record a staff member made against the drawer (an advance or a purchase). No balance and no totals.</summary>
public sealed record DrawerWithdrawalEntry(
    Guid Id,
    string Type,
    string? Category,
    string? Reason,
    decimal Amount,
    DateTimeOffset CreatedAt);

public sealed record CashLedgerEntry(
    Guid Id,
    string Type,
    string Direction,
    decimal Amount,
    string? Category,
    string? Reason,
    Guid CreatedById,
    DateTimeOffset CreatedAt);

public sealed record ShiftCashSummary(
    Guid ShiftId,
    string Status,
    decimal OpeningCash,
    decimal TotalIn,
    decimal TotalOut,
    decimal ExpectedCash,
    IReadOnlyCollection<CashLedgerEntry> Entries)
{
    /// <summary>
    /// The money out split by what it was (expense, withdrawal, stock purchase, refund, supplier payment, owner
    /// collection, adjustment). Without it a total out of 135 next to an expense report of 75 is a figure with no name
    /// for the other 60, and the owner cannot tell a purchase from a mistake.
    /// </summary>
    public IReadOnlyCollection<CashTypeTotal> OutByType { get; init; } = Array.Empty<CashTypeTotal>();
}

/// <summary>One kind of cash movement and what it came to on this shift.</summary>
public sealed record CashTypeTotal(string Type, decimal Amount);

/// <summary>
/// Cash movements on a shift's ledger (SRS FR-14, FR-15, BD-08, BD-14). Authorization and
/// shift ownership are checked by the caller; this handler only enforces business rules.
/// </summary>
public sealed class ShiftCashHandler
{
    private readonly IShiftRepository _shiftRepository;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IMoneyLedgerRepository? _ledger;
    private readonly IWithdrawalCategoryStore? _withdrawalCategories;

    public ShiftCashHandler(
        IShiftRepository shiftRepository,
        IUnitOfWork unitOfWork,
        IMoneyLedgerRepository? ledger = null,
        IWithdrawalCategoryStore? withdrawalCategories = null)
    {
        _shiftRepository = shiftRepository;
        _unitOfWork = unitOfWork;
        _ledger = ledger;
        _withdrawalCategories = withdrawalCategories;
    }

    public async Task<Result<CashMovementSnapshot>> RecordExpenseAsync(
        RecordExpenseCommand command,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(command.Category))
            return Result<CashMovementSnapshot>.Failure("An expense category is required.");

        // A purchase paid out of the drawer is two rows that must agree: the cash movement that lowers the expected cash,
        // and an expense entry so the same money shows on the expenses page, can be reversed there, and joins the
        // by-category breakdown. Both are written in one SaveChanges; the expense is linked to its cash row.
        if (_ledger is null)
        {
            return await RecordAsync(
                command.ShiftId,
                shift => shift.RecordCash(
                    CashTransactionType.Expense,
                    CashDirection.Out,
                    command.Amount,
                    command.ActorUserId,
                    command.Reason,
                    command.Category,
                    idempotencyKey: command.IdempotencyKey),
                cancellationToken);
        }

        if (command.ShiftId == Guid.Empty)
            return Result<CashMovementSnapshot>.Failure("ShiftId is required.");

        var drawerShift = await _shiftRepository.GetWithCashAsync(command.ShiftId, cancellationToken);
        if (drawerShift is null)
            return Result<CashMovementSnapshot>.Failure("Shift was not found.");

        try
        {
            var movement = drawerShift.RecordCash(
                CashTransactionType.Expense,
                CashDirection.Out,
                command.Amount,
                command.ActorUserId,
                command.Reason,
                command.Category,
                idempotencyKey: command.IdempotencyKey);

            // A retry with the same key returns the first cash row; the expense for it is written only once.
            if (await _ledger.ExpenseForCashTransactionAsync(movement.Id, cancellationToken) is null)
            {
                var entry = ExpenseEntry.Record(
                    command.Category,
                    command.Amount,
                    GhostClock.UtcNow,
                    MoneySource.Drawer,
                    command.ActorUserId,
                    shiftId: drawerShift.Id,
                    note: command.Reason,
                    cashTransactionId: movement.Id,
                    idempotencyKey: $"shift-cash:{movement.Id}");
                await _ledger.AddExpenseAsync(entry, cancellationToken);
            }

            await _unitOfWork.SaveChangesAsync(cancellationToken);

            return Result<CashMovementSnapshot>.Success(new CashMovementSnapshot(
                movement.Id,
                movement.Type.ToString(),
                movement.Amount,
                drawerShift.ExpectedCash));
        }
        catch (BusinessRuleValidationException exception)
        {
            return Result<CashMovementSnapshot>.Failure(exception.Message);
        }
        catch (PersistenceConflictException exception)
        {
            return Result<CashMovementSnapshot>.Failure(exception.Message);
        }
    }

    public async Task<Result<CashMovementSnapshot>> RecordWithdrawalAsync(
        RecordWithdrawalCommand command,
        CancellationToken cancellationToken = default)
    {
        if (!Enum.IsDefined(command.Category))
            return Result<CashMovementSnapshot>.Failure("Withdrawal category is invalid.");

        if (command.Category == WithdrawalCategory.Advance &&
            (command.BeneficiaryUserId is null || command.BeneficiaryUserId == Guid.Empty))
        {
            return Result<CashMovementSnapshot>.Failure(
                "An advance requires the staff member who receives it.");
        }

        // An "other" withdrawal may carry one of the labels the admin defined. The label is what the monthly report
        // totals, so it must be a label that is offered right now; a free-typed label would split the totals.
        var label = command.Category.ToString();
        if (command.Category == WithdrawalCategory.Other && !string.IsNullOrWhiteSpace(command.CategoryName))
        {
            var wanted = command.CategoryName!.Trim();

            if (_withdrawalCategories is null || !await _withdrawalCategories.IsActiveAsync(wanted, cancellationToken))
                return Result<CashMovementSnapshot>.Failure(
                    "That withdrawal category does not exist or is no longer offered.");

            label = wanted;
        }

        return await RecordAsync(
            command.ShiftId,
            shift => shift.RecordCash(
                CashTransactionType.Withdrawal,
                CashDirection.Out,
                command.Amount,
                command.ActorUserId,
                command.Reason,
                label,
                command.Category == WithdrawalCategory.Advance ? command.BeneficiaryUserId : null,
                idempotencyKey: command.IdempotencyKey),
            cancellationToken);
    }

    public async Task<Result<ShiftCashSummary>> GetSummaryAsync(
        Guid shiftId,
        CancellationToken cancellationToken = default)
    {
        var shift = await _shiftRepository.GetWithCashAsync(shiftId, cancellationToken);
        if (shift is null)
            return Result<ShiftCashSummary>.Failure("Shift was not found.");

        var entries = shift.CashTransactions
            .OrderBy(item => item.CreatedAt)
            .Select(item => new CashLedgerEntry(
                item.Id,
                item.Type.ToString(),
                item.Direction.ToString(),
                item.Amount,
                item.Category,
                item.Reason,
                item.CreatedById,
                item.CreatedAt))
            .ToArray();

        // The opening balance is its own field on the summary and it is also a ledger row. Counting it in the money in as
        // well made opening + in - out come out one opening balance above the expected cash, on a screen that shows all
        // four figures next to each other. It stays on the ledger below; only the totals leave it out.
        var totalIn = shift.CashTransactions
            .Where(item => item.Direction == CashDirection.In && item.Type != CashTransactionType.OpeningBalance)
            .Sum(item => item.Amount);

        return Result<ShiftCashSummary>.Success(new ShiftCashSummary(
            shift.Id,
            shift.Status.ToString(),
            shift.OpeningCash,
            totalIn,
            shift.CashTransactions.Where(item => item.Direction == CashDirection.Out).Sum(item => item.Amount),
            shift.ExpectedCash,
            entries)
        {
            OutByType = shift.CashTransactions
                .Where(item => item.Direction == CashDirection.Out)
                .GroupBy(item => item.Type)
                .Select(group => new CashTypeTotal(group.Key.ToString(), group.Sum(item => item.Amount)))
                .OrderByDescending(total => total.Amount)
                .ThenBy(total => total.Type, StringComparer.Ordinal)
                .ToArray()
        });
    }

    /// <summary>Advances, purchases and other withdrawals recorded on the shift, oldest first. Carries no balance.</summary>
    /// <summary>
    /// The drawer entries this shift took out. <paramref name="onlyRecordedBy"/> is the cashier's own id: staff read what they
    /// recorded themselves (owner, 1 Dec 2026), so an expense or an advance the Admin recorded on the same drawer is not in
    /// their reply - the drawer is counted blind and its movements are the Admin's to see.
    /// </summary>
    public async Task<Result<IReadOnlyList<DrawerWithdrawalEntry>>> GetWithdrawalsAsync(
        Guid shiftId,
        CancellationToken cancellationToken = default,
        Guid? onlyRecordedBy = null)
    {
        var shift = await _shiftRepository.GetWithCashAsync(shiftId, cancellationToken);
        if (shift is null)
            return Result<IReadOnlyList<DrawerWithdrawalEntry>>.Failure("Shift was not found.");

        IReadOnlyList<DrawerWithdrawalEntry> entries = shift.CashTransactions
            .Where(item => item.Direction == CashDirection.Out
                           && (item.Type == CashTransactionType.Withdrawal || item.Type == CashTransactionType.Expense)
                           && (onlyRecordedBy is null || item.CreatedById == onlyRecordedBy))
            .OrderBy(item => item.CreatedAt)
            .Select(item => new DrawerWithdrawalEntry(item.Id, item.Type.ToString(), item.Category, item.Reason, item.Amount, item.CreatedAt))
            .ToArray();
        return Result<IReadOnlyList<DrawerWithdrawalEntry>>.Success(entries);
    }

    private async Task<Result<CashMovementSnapshot>> RecordAsync(
        Guid shiftId,
        Func<Shift, CashTransaction> record,
        CancellationToken cancellationToken)
    {
        if (shiftId == Guid.Empty)
            return Result<CashMovementSnapshot>.Failure("ShiftId is required.");

        var shift = await _shiftRepository.GetWithCashAsync(shiftId, cancellationToken);
        if (shift is null)
            return Result<CashMovementSnapshot>.Failure("Shift was not found.");

        try
        {
            var entry = record(shift);
            await _unitOfWork.SaveChangesAsync(cancellationToken);

            return Result<CashMovementSnapshot>.Success(new CashMovementSnapshot(
                entry.Id,
                entry.Type.ToString(),
                entry.Amount,
                shift.ExpectedCash));
        }
        catch (BusinessRuleValidationException exception)
        {
            return Result<CashMovementSnapshot>.Failure(exception.Message);
        }
        catch (PersistenceConflictException exception)
        {
            return Result<CashMovementSnapshot>.Failure(exception.Message);
        }
    }
}
