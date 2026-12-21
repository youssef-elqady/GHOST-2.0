using GHOST.Application.Abstractions.Persistence;
using GHOST.Application.Common.Result;
using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Domain.Common;

namespace GHOST.Application.Suppliers;

public sealed record RecordSupplierPaymentCommand(
    Guid ActorUserId,
    string SupplierName,
    decimal Amount,
    DateTimeOffset PaidAt,
    MoneySource Source,
    Guid? ShiftId,
    Guid? ReceiptId,
    string? Note,
    string? IdempotencyKey);

public sealed record ReverseSupplierPaymentCommand(
    Guid ActorUserId,
    Guid PaymentId,
    string? Reason);

public sealed record SupplierPaymentSnapshot(
    Guid PaymentId,
    string SupplierName,
    decimal Amount,
    decimal SupplierBalanceAfter,
    Guid? ShiftId,
    Guid? CashTransactionId);

/// <summary>
/// Payments to suppliers and their reversals. A payment from the drawer writes one cash movement on the open shift, so the
/// shift close stays exact; a payment from outside the drawer only touches the supplier's account. Authorization is the
/// caller's job (Admin only); this handler enforces the business rules.
/// </summary>
public sealed class SupplierPaymentsHandler
{
    private readonly IMoneyLedgerRepository _ledger;
    private readonly IShiftRepository _shifts;
    private readonly IUnitOfWork _unitOfWork;
    private readonly GHOST.Application.Abstractions.Auditing.IAuditTrail? _audit;
    private readonly GHOST.Application.Cash.TreasuryHandler? _treasury;
    private readonly GHOST.Application.Cash.ITreasuryRepository? _treasuryRepository;
    private readonly IWriteTransaction _tx;

    public SupplierPaymentsHandler(IMoneyLedgerRepository ledger, IShiftRepository shifts, IUnitOfWork unitOfWork, GHOST.Application.Abstractions.Auditing.IAuditTrail? audit = null, GHOST.Application.Cash.TreasuryHandler? treasury = null, GHOST.Application.Cash.ITreasuryRepository? treasuryRepository = null, IWriteTransaction? writeTransaction = null)
    {
        _tx = writeTransaction ?? NoWriteTransaction.Instance;
        _treasuryRepository = treasuryRepository;
        _ledger = ledger;
        _shifts = shifts;
        _unitOfWork = unitOfWork;
        _audit = audit;
        _treasury = treasury;
    }

    public async Task<Result<SupplierPaymentSnapshot>> RecordAsync(
        RecordSupplierPaymentCommand command,
        CancellationToken cancellationToken = default)
    {
        // QA-AX03 (owner, 20 Dec 2026): a payment that settles a receipt takes the same lock the rejection takes, inside
        // one transaction, and refuses a receipt that is already rejected. Without it a payment and a rejection of the
        // same receipt could both land, which is exactly how a rejected receipt ends up carrying a live payment.
        //
        // The transaction is opened for every payment, with or without a receipt (owner, 21 Dec 2026): the treasury lock
        // is taken inside it and released by its COMMIT, never by a hand release, so a payment on account that took cash
        // from the pool must run inside one too.
        await _tx.BeginAsync(cancellationToken);
        try
        {
            if (command.ReceiptId is { } guardedReceiptId)
            {
                if (await _tx.AcquireKeyLockAsync(IdempotencyLockNames.StockReceiptPayments(guardedReceiptId), cancellationToken) == KeyLockResult.TimedOut)
                    return Result<SupplierPaymentSnapshot>.Failure("Another operation on this receipt's payments is still running. Wait a moment and try again.");

                // Read after the lock: a rejection that committed while this payment waited is visible here.
                var receiptStatus = await _ledger.ReceiptStatusAsync(guardedReceiptId, cancellationToken);
                if (receiptStatus is null)
                    return Result<SupplierPaymentSnapshot>.Failure("Receipt was not found.");
                if (receiptStatus == StockReceiptStatus.Rejected)
                    return Result<SupplierPaymentSnapshot>.Failure("This receipt was rejected, so no supplier payment can be recorded against it. Record a new receipt instead.");
            }

            // The treasury pool lock (phase-1 design, 18 Dec 2026) is taken here, after the receipt's own key lock and
            // after the receipt is known not to be rejected, so the documented order holds: key lock, then treasury, then
            // shifts, then products. RecordLockedAsync reads the balance owed and moves the cash, so both sit inside it.
            await using var poolLock = await GHOST.Application.Cash.TreasuryPoolGuard.AcquireAsync(
                _shifts as GHOST.Application.Cash.ITreasuryPoolGuardHost, cancellationToken);
            if (!poolLock.Acquired)
                return Result<SupplierPaymentSnapshot>.Failure(GHOST.Application.Cash.TreasuryPoolGuard.BusyMessage);

            var result = await RecordLockedAsync(command, cancellationToken);
            if (result.IsSuccess)
                await _tx.CommitAsync(cancellationToken);
            return result;
        }
        finally
        {
            await _tx.RollbackAsync();
        }
    }

    private async Task<Result<SupplierPaymentSnapshot>> RecordLockedAsync(
        RecordSupplierPaymentCommand command,
        CancellationToken cancellationToken)
    {

        if (!await _ledger.SupplierHasReceiptsAsync(command.SupplierName, cancellationToken))
            return Result<SupplierPaymentSnapshot>.Failure("No receipt carries this supplier's name. Pick the supplier from the list.");

        // E4: never pay a supplier more than is owed to them (a payment over the balance would hide a mistake).
        var owed = await _ledger.SupplierBalanceAsync(command.SupplierName, cancellationToken);
        if (command.Amount > owed)
            return Result<SupplierPaymentSnapshot>.Failure(
                $"The payment is more than the balance owed to this supplier ({owed:N2}).");

        Shift? shift = null;
        if (command.Source == MoneySource.Drawer)
        {
            var open = await _shifts.GetOpenShiftsWithCashAsync(cancellationToken);
            if (open.Count != 1)
                return Result<SupplierPaymentSnapshot>.Failure(
                    "A payment from the drawer needs exactly one open shift. Open a shift first, or record it as paid from outside the drawer.");

            shift = open[0];
        }

        SupplierPayment payment;
        try
        {
            payment = SupplierPayment.Record(
                command.SupplierName,
                command.Amount,
                command.PaidAt == default ? GhostClock.UtcNow : command.PaidAt,
                command.Source,
                command.ActorUserId,
                shiftId: shift?.Id,
                receiptId: command.ReceiptId,
                note: command.Note,
                idempotencyKey: command.IdempotencyKey);
        }
        catch (GHOST.Domain.Exceptions.BusinessRuleValidationException ex)
        {
            return Result<SupplierPaymentSnapshot>.Failure(ex.Message);
        }

        Guid? cashId = null;
        if (payment.Source == MoneySource.Treasury)
        {
            if (_treasury is null)
                return Result<SupplierPaymentSnapshot>.Failure("Treasury payments are not available in this setup.");
            var settlement = await _treasury.SettleAsync(new GHOST.Application.Cash.TreasurySettlementCommand(
                command.ActorUserId, payment.Amount, $"تسوية: دفعة للمورد {payment.SupplierName}",
                CashTransactionType.SupplierPayment, payment.SupplierName, null,
                nameof(SupplierPayment), payment.Id, payment.IdempotencyKey ?? $"supplier-payment:{payment.Id}"),
                cancellationToken);
            if (!settlement.IsSuccess)
                return Result<SupplierPaymentSnapshot>.Failure(settlement.Error!);
            cashId = settlement.Value!.CashTransactionId;
        }
        else if (shift is not null)
        {
            try
            {
                var movement = shift.RecordCash(
                    CashTransactionType.SupplierPayment,
                    CashDirection.Out,
                    payment.Amount,
                    command.ActorUserId,
                    reason: payment.Note ?? $"دفعة للمورد {payment.SupplierName}",
                    category: payment.SupplierName,
                    sourceType: nameof(SupplierPayment),
                    sourceId: payment.Id,
                    idempotencyKey: $"supplier-payment:{payment.Id}");
                cashId = movement.Id;
            }
            catch (GHOST.Domain.Exceptions.BusinessRuleValidationException ex)
            {
                return Result<SupplierPaymentSnapshot>.Failure(ex.Message);
            }
        }

        _audit?.Record(command.ActorUserId, "SupplierPayment.Recorded", "SupplierPayment", payment.Id.ToString(),
            System.Text.Json.JsonSerializer.Serialize(new { payment.SupplierName, payment.Amount, source = payment.Source.ToString(), payment.ShiftId, payment.ReceiptId }));
        await _ledger.AddPaymentAsync(payment, cancellationToken);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        var balance = await _ledger.SupplierBalanceAsync(payment.SupplierName, cancellationToken);
        return Result<SupplierPaymentSnapshot>.Success(
            new SupplierPaymentSnapshot(payment.Id, payment.SupplierName, payment.Amount, balance, payment.ShiftId, cashId));
    }

    public async Task<Result<SupplierPaymentSnapshot>> ReverseAsync(
        ReverseSupplierPaymentCommand command,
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
            // A reversal puts money back into the drawers and the pool, and it must happen once: the lock is taken before the
            // "already reversed" check so two reversals cannot both read "not reversed" and both pay the supplier back.
            await using var poolLock = await GHOST.Application.Cash.TreasuryPoolGuard.AcquireAsync(_shifts as GHOST.Application.Cash.ITreasuryPoolGuardHost, cancellationToken);
            if (!poolLock.Acquired)
                return Result<SupplierPaymentSnapshot>.Failure(GHOST.Application.Cash.TreasuryPoolGuard.BusyMessage);

            var original = await _ledger.GetPaymentAsync(command.PaymentId, cancellationToken);
            if (original is null)
                return Result<SupplierPaymentSnapshot>.Failure("Payment not found.");
            if (original.IsReversal)
                return Result<SupplierPaymentSnapshot>.Failure("A reversal cannot itself be reversed.");
            if (await _ledger.PaymentAlreadyReversedAsync(original.Id, cancellationToken))
                return Result<SupplierPaymentSnapshot>.Failure("This payment is already reversed.");

            // Owner, 12 Dec 2026: the reversal returns the amount to the source the payment actually came out of, not into
            // whichever drawer happens to be open. A payment can be split across drawers, a closed shift's counted cash and
            // treasury cash-ins, so the reversal walks the drawer movements the payment really produced and gives each part
            // back to its own drawer. Whatever did not leave a drawer goes back to the treasury as a named return.
            var reversal = SupplierPayment.Reverse(original, command.ActorUserId, command.Reason, original.ShiftId);
            Guid? cashId = null;
            Guid? drawerThatTookItBack = null;

            async Task<decimal> GiveBackAsync(Guid shiftId, decimal amount)
            {
                var shift = await _shifts.GetAsync(shiftId, cancellationToken);
                if (shift is null || shift.Status != ShiftStatus.Open)
                    return 0m; // a closed drawer cannot take cash: the part is returned to the treasury below
                var movement = shift.RecordCash(
                    CashTransactionType.Adjustment,
                    CashDirection.In,
                    amount,
                    command.ActorUserId,
                    reason: reversal.Note ?? "عكس دفعة مورد",
                    category: original.SupplierName,
                    sourceType: nameof(SupplierPayment),
                    sourceId: reversal.Id,
                    idempotencyKey: $"spr:{reversal.Id:N}:{shiftId.ToString("N")[..8]}");
                cashId ??= movement.Id;
                drawerThatTookItBack ??= shift.Id;
                return amount;
            }

            var returnedToDrawers = 0m;
            if (original.Source is MoneySource.Drawer or MoneySource.Treasury)
            {
                var parts = original.Source == MoneySource.Treasury && _treasuryRepository is not null
                    ? await _treasuryRepository.CashOutByShiftForSourceAsync(nameof(SupplierPayment), original.Id, cancellationToken)
                    : Array.Empty<(Guid ShiftId, decimal Amount)>();

                if (parts.Count == 0 && original.ShiftId is { } paidFrom)
                    parts = new[] { (paidFrom, original.Amount) };

                foreach (var part in parts)
                    returnedToDrawers += await GiveBackAsync(part.ShiftId, part.Amount);
            }

            // Whatever the drawers did not take back - a closed shift's counted cash, money that came in at the treasury
            // level, or a payment made outside the venue - returns to the treasury under its own purpose. It is never posted
            // into an open drawer that did not pay it.
            var toTreasury = decimal.Round(reversal.Amount - returnedToDrawers, 2, MidpointRounding.AwayFromZero);
            if (toTreasury > 0m && _treasuryRepository is not null)
            {
                await _treasuryRepository.AddCashInAsync(
                    TreasuryCashIn.Create(
                        toTreasury,
                        TreasuryCashPurpose.SupplierPaymentReversal,
                        command.ActorUserId,
                        nameof(SupplierPayment),
                        reversal.Id,
                        $"spr:{reversal.Id:N}:t"),
                    cancellationToken);
            }

            await _ledger.AddPaymentAsync(reversal, cancellationToken);
            try
            {
                await _unitOfWork.SaveChangesAsync(cancellationToken);
            }
            catch (GHOST.Application.Common.Exceptions.PersistenceConflictException)
            {
                return Result<SupplierPaymentSnapshot>.Failure("This entry is already reversed.");
            }

            // Commits only when this call opened the transaction. A nested call joins the operation above it, and that
            // operation's COMMIT is what releases the locks both of them hold.
            if (ownsTransaction)
                await _tx.CommitAsync(cancellationToken);

            var balance = await _ledger.SupplierBalanceAsync(reversal.SupplierName, cancellationToken);
            return Result<SupplierPaymentSnapshot>.Success(
                new SupplierPaymentSnapshot(reversal.Id, reversal.SupplierName, reversal.Amount, balance, reversal.ShiftId, cashId));
        }
        finally
        {
            if (ownsTransaction)
                await _tx.RollbackAsync();
        }
    }
}
