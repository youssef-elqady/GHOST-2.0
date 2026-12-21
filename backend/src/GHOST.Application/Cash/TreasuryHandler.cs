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

    /// <summary>Cash that came in or went back out at the treasury level, with what was already taken out of it.</summary>
    Task<IReadOnlyList<TreasuryCashInBalance>> GetCashInBalancesAsync(CancellationToken cancellationToken = default);

    Task AddCashInAsync(TreasuryCashIn cashIn, CancellationToken cancellationToken = default);

    Task<TreasuryCashIn?> FindCashInByIdempotencyKeyAsync(string key, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<TreasuryCashIn>> ListCashInsAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// The drawer movements a business payment produced, per shift. The reversal of that payment returns each part to the
    /// drawer it left from (owner, 12 Dec 2026), and this is how it finds them without guessing. The default answers
    /// "no drawer movement known", so a store that does not track them still compiles and the caller falls back to the
    /// shift on the payment itself.
    /// </summary>
    Task<IReadOnlyList<(Guid ShiftId, decimal Amount)>> CashOutByShiftForSourceAsync(
        string sourceType, Guid sourceId, CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<(Guid ShiftId, decimal Amount)>>(Array.Empty<(Guid, decimal)>());
}

public sealed record UncollectedClosedShift(Guid ShiftId, decimal ActualCash, decimal AlreadyCollected, decimal Uncollected);

public sealed record TreasuryPool(
    decimal PoolTotal,
    Guid? OpenShiftId,
    decimal OpenDrawerCash,
    IReadOnlyList<UncollectedClosedShift> UncollectedClosedShifts,
    IReadOnlyList<TreasuryCashInBalance> UnspentCashIns);

public sealed record CollectFromTreasuryCommand(Guid ActorUserId, decimal Amount, string? Reason, string? IdempotencyKey);

/// <summary>
/// Cash that moved at the treasury level, outside any shift (owner, 11 Dec 2026): a debt the Admin collected, or a
/// refund the venue paid back when no shift was open. A debt collection can name the debt it settles.
/// </summary>
public sealed record RecordTreasuryCashInCommand(
    Guid ActorUserId,
    decimal Amount,
    TreasuryCashPurpose Purpose,
    Guid? ManualDebtId,
    string? IdempotencyKey,
    string? SourceType = null,
    Guid? SourceId = null);

public sealed record TreasuryCashInSnapshot(Guid Id, decimal Amount, string Purpose, decimal SignedAmount);

/// <summary>A settlement (salary, supplier) paid out of the treasury pool. Same pool guard as an owner
/// collection; while a shift is open the typed cash entry rides the drawer, after hours a draw part
/// decreases the closed shift's remainder or the treasury cash-in it came out of.</summary>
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
/// minus earlier collections from it. Money that came into the treasury outside a drawer - a debt
/// collected, or a refund paid back - is part of the same pool and can be collected or spent from it.
/// The whole collection is refused when the pool is short.
/// </summary>
public sealed class TreasuryHandler
{
    private readonly IShiftRepository _shifts;
    private readonly ITreasuryRepository _treasury;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IAuditTrail _auditTrail;
    private readonly IWriteTransaction _tx;

    public TreasuryHandler(IShiftRepository shifts, ITreasuryRepository treasury, IUnitOfWork unitOfWork, IAuditTrail auditTrail,
        IWriteTransaction? writeTransaction = null)
    {
        _shifts = shifts;
        _treasury = treasury;
        _unitOfWork = unitOfWork;
        _auditTrail = auditTrail;
        // The real transaction in the API; a no-op in the unit tests that build this handler without one.
        _tx = writeTransaction ?? NoWriteTransaction.Instance;
    }

    /// <summary>
    /// Takes the one treasury pool lock for the operation in flight, so the pool this operation reads cannot move until
    /// its movement is committed. The lock is owned by the operation's transaction (owner, 21 Dec 2026): the COMMIT or
    /// the ROLLBACK of that transaction is what releases it, and nothing in this class releases it by hand. Anything the
    /// operation calls in the meantime joins the same hold.
    /// </summary>
    public Task<ITreasuryPoolLease> AcquirePoolAsync(CancellationToken cancellationToken = default)
        => TreasuryPoolGuard.AcquireAsync(_shifts as ITreasuryPoolGuardHost, cancellationToken);

    public async Task<Result<TreasuryPool>> GetPoolAsync(CancellationToken cancellationToken = default)
    {
        var open = await _shifts.GetOpenShiftsWithCashAsync(cancellationToken);
        if (open.Count > 1)
            return Result<TreasuryPool>.Failure("More than one shift is open. Close the extra shift first.");

        var closed = open.Count == 1 ? null : await _treasury.GetLatestClosedShiftCashAsync(cancellationToken);
        var cashIns = await _treasury.GetCashInBalancesAsync(cancellationToken);

        return Result<TreasuryPool>.Success(TreasuryPoolCalculator.Compute(open, closed, cashIns));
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

    /// <summary>
    /// Cash arriving at the treasury with no drawer behind it: a debt the Admin collected, or a refund the venue pays
    /// back. The reason is one of the two on his list, never free text, and the amount cannot be negative - a refund is
    /// an outflow by its purpose, not by its sign.
    /// </summary>
    public async Task<Result<TreasuryCashInSnapshot>> RecordCashInAsync(
        RecordTreasuryCashInCommand command,
        CancellationToken cancellationToken = default)
    {
        // The treasury lock is transaction-owned (owner, 21 Dec 2026): it is taken inside this operation's own
        // transaction and released by the COMMIT or the ROLLBACK at the end of it, never by a hand release. A call made
        // from inside another money operation joins that operation's transaction and commits nothing of its own.
        var ownsTransaction = !_tx.IsOpen;
        Console.WriteLine($"[diag] {nameof(RecordCashInAsync)} ownsTransaction={ownsTransaction} IsOpen={_tx.IsOpen} tx={_tx.GetType().Name}");
        if (ownsTransaction)
            await _tx.BeginAsync(cancellationToken);
        try
        {
            if (command.ActorUserId == Guid.Empty)
                return Result<TreasuryCashInSnapshot>.Failure("The acting user is required.");

            // The pool is read below (a refund is paid out of cash the venue holds), so the lock is taken first: no other
            // movement can read or spend the pool until this cash-in is committed.
            await using var poolLock = await AcquirePoolAsync(cancellationToken);
            if (!poolLock.Acquired)
                return Result<TreasuryCashInSnapshot>.Failure(TreasuryPoolGuard.BusyMessage);

            var key = string.IsNullOrWhiteSpace(command.IdempotencyKey) ? null : command.IdempotencyKey.Trim();
            if (key is not null && await _treasury.FindCashInByIdempotencyKeyAsync(key, cancellationToken) is { } already)
            {
                if (already.Amount != command.Amount || already.Purpose != command.Purpose)
                    return Result<TreasuryCashInSnapshot>.Failure("This idempotency key was already used for a different cash movement.");
                return Result<TreasuryCashInSnapshot>.Success(Snapshot(already));
            }

            TreasuryCashIn cashIn;
            try
            {
                // A named source wins over the debt link: a reversal points at the movement it gives back.
                var (sourceType, sourceId) = command.SourceId is { } linked
                    ? (command.SourceType, (Guid?)linked)
                    : (command.ManualDebtId is null ? null : nameof(ManualDebt), command.ManualDebtId);
                cashIn = TreasuryCashIn.Create(
                    command.Amount,
                    command.Purpose,
                    command.ActorUserId,
                    sourceType,
                    sourceId,
                    key);
            }
            catch (BusinessRuleValidationException exception)
            {
                return Result<TreasuryCashInSnapshot>.Failure(exception.Message);
            }

            // A refund is paid out of cash the venue really holds: the pool must cover it before anything is written.
            if (cashIn.IsOutflow)
            {
                var pool = await GetPoolAsync(cancellationToken);
                if (!pool.IsSuccess)
                    return Result<TreasuryCashInSnapshot>.Failure(pool.Error!);
                if (command.Amount > pool.Value!.PoolTotal)
                    return Result<TreasuryCashInSnapshot>.Failure("The treasury does not hold enough cash for this refund.");
            }

            await _treasury.AddCashInAsync(cashIn, cancellationToken);
            _auditTrail.Record(
                command.ActorUserId, "Treasury.CashIn", "TreasuryCashIn", cashIn.Id.ToString(),
                JsonSerializer.Serialize(new { cashIn.Amount, purpose = cashIn.Purpose.ToString(), cashIn.SourceType, cashIn.SourceId }));
            await _unitOfWork.SaveChangesAsync(cancellationToken);
            // Commits only when this call opened the transaction. A nested call joins the operation above it, and that
            // operation's COMMIT is what releases the locks both of them hold.
            if (ownsTransaction)
                await _tx.CommitAsync(cancellationToken);

            return Result<TreasuryCashInSnapshot>.Success(Snapshot(cashIn));
        }
        finally
        {
            if (ownsTransaction)
                await _tx.RollbackAsync();
        }
    }

    private static TreasuryCashInSnapshot Snapshot(TreasuryCashIn cashIn)
        => new(cashIn.Id, cashIn.Amount, cashIn.Purpose.ToString(), cashIn.SignedAmount);

    /// <summary>
    /// A settlement paid out of the treasury pool. Same pool guard as an owner collection; while a shift is open the
    /// typed cash entry rides the drawer, after hours a draw part decreases the closed shift's remainder or the treasury
    /// cash-in it came out of.
    ///
    /// The caller owns the pool lock and the save: it takes the lock before calling this (AcquirePoolAsync), stages the
    /// draw here, saves it with its own business row, and only then commits. Nothing is taken here on purpose - a hold
    /// opened and released inside this method would end before the caller's save and protect nothing.
    /// </summary>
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

        var allocation = TreasuryPoolCalculator.Allocate(pool.Value, command.Amount);
        if (allocation.Count == 0 || allocation.Sum(part => part.Amount) != command.Amount)
            return Result<TreasurySettlementSnapshot>.Failure("The treasury does not hold enough cash for this payment.");

        try
        {
            Guid? cashId = null;
            Guid? shiftId = null;
            foreach (var part in allocation)
            {
                if (part.CashInId is { } cashInId)
                {
                    draw.AddCashInPart(cashInId, part.Amount);
                    continue;
                }

                if (part.ShiftId is not { } partShiftId)
                    return Result<TreasurySettlementSnapshot>.Failure("The treasury does not hold enough cash for this payment.");

                if (!part.ShiftWasOpen)
                {
                    draw.AddPart(partShiftId, part.Amount, shiftWasOpen: false);
                    continue;
                }

                var shift = await _shifts.GetWithCashAsync(partShiftId, cancellationToken);
                if (shift is null)
                    return Result<TreasurySettlementSnapshot>.Failure("Shift was not found.");

                var movement = shift.RecordCash(
                    command.CashType, CashDirection.Out, part.Amount,
                    command.ActorUserId, draw.Reason, command.Category,
                    beneficiaryUserId: command.BeneficiaryUserId,
                    sourceType: command.SourceType, sourceId: command.SourceId,
                    idempotencyKey: key is null ? null : $"{key}:cash:{draw.Parts.Count}");
                cashId ??= movement.Id;
                shiftId ??= shift.Id;
                draw.AddPart(shift.Id, part.Amount, shiftWasOpen: true);
            }

            await _treasury.AddDrawAsync(draw, cancellationToken);
            _auditTrail.Record(
                command.ActorUserId, "Treasury.Settled", "TreasuryDraw", draw.Id.ToString(),
                JsonSerializer.Serialize(new { amount = draw.Amount, reason = draw.Reason, cashType = command.CashType.ToString(), sourceType = command.SourceType, sourceId = command.SourceId, parts = draw.Parts.Select(p => new { p.ShiftId, p.CashInId, p.Amount, p.ShiftWasOpen }) }));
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
        // The treasury lock is transaction-owned (owner, 21 Dec 2026): it is taken inside this operation's own
        // transaction and released by the COMMIT or the ROLLBACK at the end of it, never by a hand release. A call made
        // from inside another money operation joins that operation's transaction and commits nothing of its own.
        var ownsTransaction = !_tx.IsOpen;
        Console.WriteLine($"[diag] {nameof(CollectAsync)} ownsTransaction={ownsTransaction} IsOpen={_tx.IsOpen} tx={_tx.GetType().Name}");
        if (ownsTransaction)
            await _tx.BeginAsync(cancellationToken);
        try
        {
            if (command.ActorUserId == Guid.Empty)
                return Result<TreasuryCollectionSnapshot>.Failure("The collecting user is required.");

            // One collection at a time: the lock is taken before the pool is read, and released only when the collection is
            // committed. A second collection therefore reads the drawer after this one has left it.
            await using var poolLock = await AcquirePoolAsync(cancellationToken);
            if (!poolLock.Acquired)
                return Result<TreasuryCollectionSnapshot>.Failure(TreasuryPoolGuard.BusyMessage);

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

            var allocation = TreasuryPoolCalculator.Allocate(pool.Value, command.Amount);
            if (allocation.Count == 0 || allocation.Sum(part => part.Amount) != command.Amount)
                return Result<TreasuryCollectionSnapshot>.Failure("The treasury does not hold enough cash for this collection.");

            try
            {
                var index = 0;
                foreach (var part in allocation)
                {
                    index++;
                    if (part.CashInId is { } cashInId)
                    {
                        draw.AddCashInPart(cashInId, part.Amount);
                        continue;
                    }

                    if (part.ShiftId is not { } partShiftId)
                        return Result<TreasuryCollectionSnapshot>.Failure("The treasury does not hold enough cash for this collection.");

                    if (!part.ShiftWasOpen)
                    {
                        draw.AddPart(partShiftId, part.Amount, shiftWasOpen: false);
                        continue;
                    }

                    var shift = await _shifts.GetWithCashAsync(partShiftId, cancellationToken);
                    if (shift is null)
                        return Result<TreasuryCollectionSnapshot>.Failure("Shift was not found.");

                    shift.RecordCash(
                        CashTransactionType.OwnerCollection, CashDirection.Out, part.Amount,
                        command.ActorUserId, draw.Reason, "OwnerCollection",
                        sourceType: "TreasuryDraw", sourceId: draw.Id,
                        idempotencyKey: key is null ? null : $"treasury:{key}:{index}");
                    draw.AddPart(shift.Id, part.Amount, shiftWasOpen: true);
                }

                await _treasury.AddDrawAsync(draw, cancellationToken);
                _auditTrail.Record(
                    command.ActorUserId, "Treasury.OwnerCollected", "TreasuryDraw", draw.Id.ToString(),
                    JsonSerializer.Serialize(new { amount = draw.Amount, reason = draw.Reason, parts = draw.Parts.Select(p => new { p.ShiftId, p.CashInId, p.Amount, p.ShiftWasOpen }) }));
                await _unitOfWork.SaveChangesAsync(cancellationToken);
                // Commits only when this call opened the transaction. A nested call joins the operation above it, and that
            // operation's COMMIT is what releases the locks both of them hold.
            if (ownsTransaction)
                await _tx.CommitAsync(cancellationToken);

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
        finally
        {
            if (ownsTransaction)
                await _tx.RollbackAsync();
        }
    }
}
