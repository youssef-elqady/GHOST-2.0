using System.Text.Json;
using GHOST.Application.Abstractions.Auditing;
using GHOST.Application.Abstractions.Persistence;
using GHOST.Application.Cash;
using GHOST.Application.Common.Exceptions;
using GHOST.Application.Common.Result;
using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Domain.Exceptions;

namespace GHOST.Application.Payables;

/// <summary>Repay the admin out of the treasury, in full or in part (design 3, approved 11 Dec 2026).</summary>
public sealed record SettleAdminPayableCommand(
    Guid ActorUserId,
    Guid PayableId,
    decimal Amount,
    string? Note,
    string? IdempotencyKey);

public sealed record AdminPayableSettlementSnapshot(
    Guid PayableId,
    Guid SettlementId,
    decimal Amount,
    decimal Settled,
    decimal Remaining,
    Guid? CashTransactionId,
    Guid? DrawId);

/// <summary>
/// The repayment side of the admin's payables. The payable itself is written beside the expense he paid from his pocket
/// (ExpensesHandler), so the two can never disagree about what was paid. A repayment goes out on the existing settlement
/// path - guarded by what the treasury actually holds, riding the open drawer or a closed shift's remainder - and then
/// records which movement carried it. Admin only: the caller checks the role.
/// </summary>
public sealed class AdminPayablesHandler
{
    private readonly IAdminPayableStore _payables;
    private readonly TreasuryHandler _treasury;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IAuditTrail _audit;
    private readonly IWriteTransaction _tx;

    public AdminPayablesHandler(
        IAdminPayableStore payables,
        TreasuryHandler treasury,
        IUnitOfWork unitOfWork,
        IAuditTrail audit,
        IWriteTransaction? writeTransaction = null)
    {
        _payables = payables;
        _treasury = treasury;
        _unitOfWork = unitOfWork;
        _audit = audit;
        // The real transaction in the API; a no-op in the unit tests that build this handler without one.
        _tx = writeTransaction ?? NoWriteTransaction.Instance;
    }

    public async Task<Result<AdminPayableSettlementSnapshot>> SettleAsync(
        SettleAdminPayableCommand command,
        CancellationToken cancellationToken = default)
    {
        // The treasury lock is transaction-owned (owner, 21 Dec 2026): it is taken inside this operation's own
        // transaction and released by the COMMIT or the ROLLBACK at the end of it, never by a hand release. A call made
        // from inside another money operation joins that operation's transaction and commits nothing of its own.
        var ownsTransaction = !_tx.IsOpen;
        Console.WriteLine($"[diag] {nameof(SettleAsync)} ownsTransaction={ownsTransaction} IsOpen={_tx.IsOpen} tx={_tx.GetType().Name}");
        if (ownsTransaction)
            await _tx.BeginAsync(cancellationToken);
        try
        {
            if (command.ActorUserId == Guid.Empty)
                return Result<AdminPayableSettlementSnapshot>.Failure("The acting user is required.");

            // The repayment settles against the treasury pool below, so it takes the one pool lock before it reads anything
            // and holds it until the repayment is committed. The treasury handler lends the lock so this handler does not
            // need a second dependency to reach it.
            await using var poolLock = await _treasury.AcquirePoolAsync(cancellationToken);
            if (!poolLock.Acquired)
                return Result<AdminPayableSettlementSnapshot>.Failure(TreasuryPoolGuard.BusyMessage);

            var payable = await _payables.GetAsync(command.PayableId, cancellationToken);
            if (payable is null)
                return Result<AdminPayableSettlementSnapshot>.Failure("The payable was not found.");

            // An expense reversed after it was recorded leaves nothing owed, so its payable is closed: paying it would take
            // money out of the treasury for a cost the books no longer carry.
            if (payable.ExpenseEntryId is { } expenseId && await _payables.ExpenseReversedAsync(expenseId, cancellationToken))
                return Result<AdminPayableSettlementSnapshot>.Failure(
                    "The expense behind this payable was reversed, so the venue no longer owes it.");

            var key = string.IsNullOrWhiteSpace(command.IdempotencyKey) ? null : command.IdempotencyKey.Trim();

            // A retry of the same tap returns the repayment it already made: this is money leaving the treasury.
            if (key is not null)
            {
                var already = await _payables.SettlementByKeyAsync(key, cancellationToken);
                if (already is not null)
                {
                    // The key is unique across every repayment, so one already used on another payable is not this tap
                    // repeated: answering with that repayment would tell the admin a payable was paid when it was not.
                    if (already.PayableId != payable.Id)
                        return Result<AdminPayableSettlementSnapshot>.Failure(
                            "This idempotency key was already used for a repayment on another payable.");
                    if (already.Amount != command.Amount)
                        return Result<AdminPayableSettlementSnapshot>.Failure(
                            "This idempotency key was already used for a different repayment.");
                    return Result<AdminPayableSettlementSnapshot>.Success(new AdminPayableSettlementSnapshot(
                        payable.Id, already.Id, already.Amount, payable.SettledAmount, payable.Remaining,
                        already.CashTransactionId, already.DrawId));
                }
            }

            if (command.Amount <= 0 || decimal.Round(command.Amount, 2) != command.Amount)
                return Result<AdminPayableSettlementSnapshot>.Failure(
                    "A repayment must be greater than zero with at most two decimal places.");
            if (command.Amount > payable.Remaining)
                return Result<AdminPayableSettlementSnapshot>.Failure(
                    $"The amount is more than what is still owed on this payable ({payable.Remaining:N2}).");

            var note = string.IsNullOrWhiteSpace(command.Note) ? null : command.Note.Trim();
            var reason = SettlementReason(payable.Reason, note);

            var settlement = await _treasury.SettleAsync(
                new TreasurySettlementCommand(
                    command.ActorUserId,
                    command.Amount,
                    reason,
                    CashTransactionType.AdminPayableRepayment,
                    "مستحقات الأدمن",
                    BeneficiaryUserId: payable.CreatedById,
                    SourceType: nameof(AdminPayable),
                    SourceId: payable.Id,
                    IdempotencyKey: key is null ? null : $"payable:{key}"),
                cancellationToken);
            if (!settlement.IsSuccess)
                return Result<AdminPayableSettlementSnapshot>.Failure(settlement.Error!);

            AdminPayableSettlement row;
            try
            {
                // While a shift is open the repayment rides that drawer and the settlement names the drawer movement; after
                // hours it comes off the closed shift's remainder and the settlement names the treasury draw instead. One
                // of the two, exactly as the approved design says, so a repayment can never point at two different pools.
                row = payable.Settle(
                    command.Amount,
                    settlement.Value!.CashTransactionId,
                    settlement.Value.CashTransactionId is null ? settlement.Value.DrawId : null,
                    Domain.Common.GhostClock.UtcNow,
                    key);
            }
            catch (BusinessRuleValidationException exception)
            {
                // The treasury already added the draw and its cash movement to this unit of work. The payable refused the
                // repayment, so those rows are detached: nothing this request built may be written by a later save.
                if (_unitOfWork is ITrackedChangeCleanup cleanup)
                    cleanup.DiscardAddedChanges();
                return Result<AdminPayableSettlementSnapshot>.Failure(exception.Message);
            }

            _audit.Record(command.ActorUserId, "AdminPayable.Settled", nameof(AdminPayable), payable.Id.ToString(),
                JsonSerializer.Serialize(new
                {
                    payableId = payable.Id,
                    amount = row.Amount,
                    settled = payable.SettledAmount,
                    remaining = payable.Remaining,
                    cashTransactionId = row.CashTransactionId,
                    drawId = row.DrawId,
                    note
                }));

            try
            {
                await _unitOfWork.SaveChangesAsync(cancellationToken);
            }
            catch (PersistenceConflictException)
            {
                // The save failed, so nothing was written - but the draw, the cash movement and the settlement are still
                // tracked as Added on this unit of work. They are detached so a later save in the same scope cannot write
                // a repayment the admin was told did not happen.
                if (_unitOfWork is ITrackedChangeCleanup cleanup)
                    cleanup.DiscardAddedChanges();
                return Result<AdminPayableSettlementSnapshot>.Failure(
                    "The payable changed at the same moment this repayment was being saved. Nothing was written; try again.");
            }

            // Commits only when this call opened the transaction. A nested call joins the operation above it, and that
            // operation's COMMIT is what releases the locks both of them hold.
            if (ownsTransaction)
                await _tx.CommitAsync(cancellationToken);

            return Result<AdminPayableSettlementSnapshot>.Success(new AdminPayableSettlementSnapshot(
                payable.Id, row.Id, row.Amount, payable.SettledAmount, payable.Remaining,
                row.CashTransactionId, row.DrawId));
        }
        finally
        {
            if (ownsTransaction)
                await _tx.RollbackAsync();
        }
    }

    /// <summary>
    /// What the cash movement and the treasury draw say the money went out for: the payable's own reason, with the note
    /// the admin typed when there is one, kept inside the 500 characters the treasury draw allows.
    /// </summary>
    private static string SettlementReason(string payableReason, string? note)
    {
        var text = string.IsNullOrWhiteSpace(note)
            ? $"ردّ مستحق: {payableReason}"
            : $"ردّ مستحق: {payableReason} - {note}";
        return text.Length <= TreasuryDraw.MaxReasonLength
            ? text
            : text[..TreasuryDraw.MaxReasonLength];
    }
}
