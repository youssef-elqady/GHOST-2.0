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

    public SupplierPaymentsHandler(IMoneyLedgerRepository ledger, IShiftRepository shifts, IUnitOfWork unitOfWork, GHOST.Application.Abstractions.Auditing.IAuditTrail? audit = null, GHOST.Application.Cash.TreasuryHandler? treasury = null)
    {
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
        var original = await _ledger.GetPaymentAsync(command.PaymentId, cancellationToken);
        if (original is null)
            return Result<SupplierPaymentSnapshot>.Failure("Payment not found.");
        if (original.IsReversal)
            return Result<SupplierPaymentSnapshot>.Failure("A reversal cannot itself be reversed.");
        if (await _ledger.PaymentAlreadyReversedAsync(original.Id, cancellationToken))
            return Result<SupplierPaymentSnapshot>.Failure("This payment is already reversed.");

        // A treasury settlement took the money out of the drawer while a shift was open, or off the closed shift's
        // remainder after hours. Either way the reversal has to put it back where a person can see it: the open drawer, as
        // an Adjustment In (owner, 8 Dec 2026: option A). With no single open shift there is nowhere to put it, so the
        // reversal is refused before anything is written rather than leaving the money returned on paper only.
        Shift? shift = null;
        if (original.Source is MoneySource.Drawer or MoneySource.Treasury)
        {
            shift = original.ShiftId is { } shiftId ? await _shifts.GetWithCashAsync(shiftId, cancellationToken) : null;
            if (shift is null || shift.Status != ShiftStatus.Open)
            {
                var open = await _shifts.GetOpenShiftsWithCashAsync(cancellationToken);
                if (open.Count != 1)
                    return Result<SupplierPaymentSnapshot>.Failure(
                        "The drawer that paid this is closed and there is no single open shift to take the money back into.");
                shift = open[0];
            }
        }

        var reversal = SupplierPayment.Reverse(original, command.ActorUserId, command.Reason, shift?.Id);
        Guid? cashId = null;
        if (shift is not null)
        {
            var movement = shift.RecordCash(
                CashTransactionType.Adjustment,
                CashDirection.In,
                reversal.Amount,
                command.ActorUserId,
                reason: reversal.Note ?? "عكس دفعة مورد",
                category: original.SupplierName,
                sourceType: nameof(SupplierPayment),
                sourceId: reversal.Id,
                idempotencyKey: $"supplier-payment-reversal:{reversal.Id}");
            cashId = movement.Id;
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

        var balance = await _ledger.SupplierBalanceAsync(reversal.SupplierName, cancellationToken);
        return Result<SupplierPaymentSnapshot>.Success(
            new SupplierPaymentSnapshot(reversal.Id, reversal.SupplierName, reversal.Amount, balance, reversal.ShiftId, cashId));
    }
}
