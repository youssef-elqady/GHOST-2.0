using System.Text.Json;
using GHOST.Application.Abstractions.Auditing;
using GHOST.Application.Abstractions.Persistence;
using GHOST.Application.Common.Exceptions;
using GHOST.Application.Common.Result;
using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Domain.Exceptions;

namespace GHOST.Application.Cash;

/// <summary>The latest closed shift's counted cash and how much of it was already collected.</summary>
public sealed record ClosedShiftCashSnapshot(Guid ShiftId, decimal ActualCash, DateTimeOffset ClosedAt, decimal AlreadyCollected);

public interface ITreasuryRepository
{
    Task<ClosedShiftCashSnapshot?> GetLatestClosedShiftCashAsync(CancellationToken cancellationToken = default);

    Task AddDrawAsync(TreasuryDraw draw, CancellationToken cancellationToken = default);

    Task<TreasuryDraw?> FindDrawByIdempotencyKeyAsync(string key, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<TreasuryDraw>> ListDrawsAsync(CancellationToken cancellationToken = default);
}

public sealed record UncollectedClosedShift(Guid ShiftId, decimal ActualCash, decimal AlreadyCollected, decimal Uncollected);

public sealed record TreasuryPool(
    decimal PoolTotal,
    Guid? OpenShiftId,
    decimal OpenDrawerCash,
    IReadOnlyList<UncollectedClosedShift> UncollectedClosedShifts);

public sealed record CollectFromTreasuryCommand(Guid ActorUserId, decimal Amount, string? Reason, string? IdempotencyKey);

/// <summary>A settlement (salary, supplier) paid out of the treasury pool. Same pool guard as an owner
/// collection; while a shift is open the typed cash entry rides the drawer, after hours a draw part
/// decreases the closed shift's remainder.</summary>
public sealed record TreasurySettlementCommand(
    Guid ActorUserId,
    decimal Amount,
    string Reason,
    CashTransactionType CashType,
    string? Category,
    Guid? BeneficiaryUserId,
    string SourceType,
    Guid SourceId,
    string? IdempotencyKey);

public sealed record TreasurySettlementSnapshot(Guid DrawId, Guid? CashTransactionId, Guid? ShiftId);

public sealed record TreasuryCollectionSnapshot(Guid DrawId, decimal Amount, decimal PoolAfter);

/// <summary>
/// The owner collects cash from the venue's one treasury (admin only; the caller checks the role).
/// While a shift is open the pool is that drawer's expected cash, and the collection leaves it as an
/// OwnerCollection cash entry. With no shift open the pool is the latest closed shift's counted cash
/// minus earlier collections from it. The whole collection is refused when the pool is short.
/// </summary>
public sealed class TreasuryHandler
{
    private readonly IShiftRepository _shifts;
    private readonly ITreasuryRepository _treasury;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IAuditTrail _auditTrail;

    public TreasuryHandler(IShiftRepository shifts, ITreasuryRepository treasury, IUnitOfWork unitOfWork, IAuditTrail auditTrail)
    {
        _shifts = shifts;
        _treasury = treasury;
        _unitOfWork = unitOfWork;
        _auditTrail = auditTrail;
    }

    public async Task<Result<TreasuryPool>> GetPoolAsync(CancellationToken cancellationToken = default)
    {
        var open = await _shifts.GetOpenShiftsWithCashAsync(cancellationToken);
        if (open.Count > 1)
            return Result<TreasuryPool>.Failure("More than one shift is open. Close the extra shift first.");

        if (open.Count == 1)
            return Result<TreasuryPool>.Success(new TreasuryPool(open[0].ExpectedCash, open[0].Id, open[0].ExpectedCash, Array.Empty<UncollectedClosedShift>()));

        var closed = await _treasury.GetLatestClosedShiftCashAsync(cancellationToken);
        if (closed is null)
            return Result<TreasuryPool>.Success(new TreasuryPool(0m, null, 0m, Array.Empty<UncollectedClosedShift>()));

        var left = Math.Max(0m, closed.ActualCash - closed.AlreadyCollected);
        return Result<TreasuryPool>.Success(new TreasuryPool(
            left, null, 0m,
            new[] { new UncollectedClosedShift(closed.ShiftId, closed.ActualCash, closed.AlreadyCollected, left) }));
    }

    /// <summary>
    /// What the next shift opens with: the drawer's balance right now. That is the last closing minus whatever the
    /// owner already collected from it, and zero when no shift has ever closed. Null while a shift is still open,
    /// because then there is no next opening to suggest.
    /// </summary>
    public async Task<decimal?> GetExpectedOpeningAsync(CancellationToken cancellationToken = default)
    {
        // One source with the open rule: the suggestion the shift screen shows and the figure OpenShiftHandler validates
        // are both read from IShiftRepository.CashInDrawerNowAsync, so the screen cannot offer a number the server refuses.
        // It used to be derived here from the treasury pool instead, which answered 0 whenever that pool had nothing
        // uncollected and refused to open while the drawer really held money (owner, 8 Dec 2026, from the C18 probe).
        var open = await _shifts.GetOpenShiftsWithCashAsync(cancellationToken);
        if (open.Count > 0)
            return null; // a shift is open: there is no next opening to suggest
        return await _shifts.CashInDrawerNowAsync(cancellationToken) ?? 0m;
    }

    public async Task<Result<TreasurySettlementSnapshot>> SettleAsync(
        TreasurySettlementCommand command,
        CancellationToken cancellationToken = default)
    {
        if (command.ActorUserId == Guid.Empty)
            return Result<TreasurySettlementSnapshot>.Failure("The acting user is required.");
        if (command.SourceId == Guid.Empty || string.IsNullOrWhiteSpace(command.SourceType))
            return Result<TreasurySettlementSnapshot>.Failure("The settlement source is required.");

        var key = string.IsNullOrWhiteSpace(command.IdempotencyKey) ? null : $"settle:{command.IdempotencyKey.Trim()}";
        if (key is not null)
        {
            var existing = await _treasury.FindDrawByIdempotencyKeyAsync(key, cancellationToken);
            if (existing is not null)
            {
                if (existing.Amount != command.Amount)
                    return Result<TreasurySettlementSnapshot>.Failure("This idempotency key was already used for a different cash movement.");
                return Result<TreasurySettlementSnapshot>.Success(new TreasurySettlementSnapshot(existing.Id, null, null));
            }
        }

        TreasuryDraw draw;
        try
        {
            draw = TreasuryDraw.Create(command.ActorUserId, command.Amount, command.Reason, key);
        }
        catch (BusinessRuleValidationException exception)
        {
            return Result<TreasurySettlementSnapshot>.Failure(exception.Message);
        }

        var pool = await GetPoolAsync(cancellationToken);
        if (!pool.IsSuccess)
            return Result<TreasurySettlementSnapshot>.Failure(pool.Error!);
        if (command.Amount > pool.Value!.PoolTotal)
            return Result<TreasurySettlementSnapshot>.Failure("The treasury does not hold enough cash for this payment.");

        try
        {
            Guid? cashId = null;
            Guid? shiftId = null;
            if (pool.Value.OpenShiftId is { } openId)
            {
                var shift = await _shifts.GetWithCashAsync(openId, cancellationToken);
                if (shift is null)
                    return Result<TreasurySettlementSnapshot>.Failure("Shift was not found.");

                var movement = shift.RecordCash(
                    command.CashType, CashDirection.Out, command.Amount,
                    command.ActorUserId, draw.Reason, command.Category,
                    beneficiaryUserId: command.BeneficiaryUserId,
                    sourceType: command.SourceType, sourceId: command.SourceId,
                    idempotencyKey: key is null ? null : $"{key}:cash");
                cashId = movement.Id;
                shiftId = shift.Id;
                draw.AddPart(shift.Id, command.Amount, shiftWasOpen: true);
            }
            else
            {
                var closed = pool.Value.UncollectedClosedShifts[0];
                draw.AddPart(closed.ShiftId, command.Amount, shiftWasOpen: false);
            }

            await _treasury.AddDrawAsync(draw, cancellationToken);
            _auditTrail.Record(
                command.ActorUserId, "Treasury.Settled", "TreasuryDraw", draw.Id.ToString(),
                JsonSerializer.Serialize(new { amount = draw.Amount, reason = draw.Reason, cashType = command.CashType.ToString(), sourceType = command.SourceType, sourceId = command.SourceId, parts = draw.Parts.Select(p => new { p.ShiftId, p.Amount, p.ShiftWasOpen }) }));
            // The caller saves: the settlement and its business row (expense / supplier payment) commit atomically.

            return Result<TreasurySettlementSnapshot>.Success(new TreasurySettlementSnapshot(draw.Id, cashId, shiftId));
        }
        catch (BusinessRuleValidationException exception)
        {
            return Result<TreasurySettlementSnapshot>.Failure(exception.Message);
        }
    }

    public async Task<Result<TreasuryCollectionSnapshot>> CollectAsync(
        CollectFromTreasuryCommand command,
        CancellationToken cancellationToken = default)
    {
        if (command.ActorUserId == Guid.Empty)
            return Result<TreasuryCollectionSnapshot>.Failure("The collecting user is required.");

        var key = string.IsNullOrWhiteSpace(command.IdempotencyKey) ? null : command.IdempotencyKey.Trim();
        if (key is not null)
        {
            var existing = await _treasury.FindDrawByIdempotencyKeyAsync(key, cancellationToken);
            if (existing is not null)
            {
                if (existing.Amount != command.Amount)
                    return Result<TreasuryCollectionSnapshot>.Failure("This idempotency key was already used for a different cash movement.");
                var poolNow = await GetPoolAsync(cancellationToken);
                return Result<TreasuryCollectionSnapshot>.Success(new TreasuryCollectionSnapshot(
                    existing.Id, existing.Amount, poolNow.IsSuccess ? poolNow.Value!.PoolTotal : 0m));
            }
        }

        TreasuryDraw draw;
        try
        {
            draw = TreasuryDraw.Create(command.ActorUserId, command.Amount, command.Reason ?? string.Empty, key);
        }
        catch (BusinessRuleValidationException exception)
        {
            return Result<TreasuryCollectionSnapshot>.Failure(exception.Message);
        }

        var pool = await GetPoolAsync(cancellationToken);
        if (!pool.IsSuccess)
            return Result<TreasuryCollectionSnapshot>.Failure(pool.Error!);

        if (command.Amount > pool.Value!.PoolTotal)
            return Result<TreasuryCollectionSnapshot>.Failure("The treasury does not hold enough cash for this collection.");

        try
        {
            if (pool.Value.OpenShiftId is { } openId)
            {
                var shift = await _shifts.GetWithCashAsync(openId, cancellationToken);
                if (shift is null)
                    return Result<TreasuryCollectionSnapshot>.Failure("Shift was not found.");

                shift.RecordCash(
                    CashTransactionType.OwnerCollection, CashDirection.Out, command.Amount,
                    command.ActorUserId, draw.Reason, "OwnerCollection",
                    sourceType: "TreasuryDraw", sourceId: draw.Id,
                    idempotencyKey: key is null ? null : $"treasury:{key}");
                draw.AddPart(shift.Id, command.Amount, shiftWasOpen: true);
            }
            else
            {
                var closed = pool.Value.UncollectedClosedShifts[0];
                draw.AddPart(closed.ShiftId, command.Amount, shiftWasOpen: false);
            }

            await _treasury.AddDrawAsync(draw, cancellationToken);
            _auditTrail.Record(
                command.ActorUserId, "Treasury.OwnerCollected", "TreasuryDraw", draw.Id.ToString(),
                JsonSerializer.Serialize(new { amount = draw.Amount, reason = draw.Reason, parts = draw.Parts.Select(p => new { p.ShiftId, p.Amount, p.ShiftWasOpen }) }));
            await _unitOfWork.SaveChangesAsync(cancellationToken);

            return Result<TreasuryCollectionSnapshot>.Success(new TreasuryCollectionSnapshot(
                draw.Id, draw.Amount, pool.Value.PoolTotal - draw.Amount));
        }
        catch (BusinessRuleValidationException exception)
        {
            return Result<TreasuryCollectionSnapshot>.Failure(exception.Message);
        }
        catch (PersistenceConflictException exception)
        {
            return Result<TreasuryCollectionSnapshot>.Failure(exception.Message);
        }
    }
}
