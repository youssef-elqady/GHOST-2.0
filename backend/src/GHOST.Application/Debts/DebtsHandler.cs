using System.Text.Json;
using GHOST.Application.Abstractions.Auditing;
using GHOST.Application.Abstractions.Persistence;
using GHOST.Application.Common.Exceptions;
using GHOST.Application.Common.Result;
using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Domain.Exceptions;

namespace GHOST.Application.Debts;

public sealed record DebtRow(
    Guid SaleId,
    string InvoiceNumber,
    string CustomerName,
    decimal Amount,
    decimal Paid,
    decimal Remaining,
    DateTimeOffset CreatedAt,
    string Status,
    Guid ShiftId = default,
    string? CashierName = null);

public sealed record DebtPaymentRow(Guid Id, decimal Amount, DateTimeOffset CreatedAt, string? Note);

public sealed record DebtDetail(DebtRow Debt, IReadOnlyList<DebtPaymentRow> Payments);

public sealed record DebtSummary(IReadOnlyList<DebtRow> Items, decimal TotalOutstanding, int OpenCount);

public sealed record RecordDebtPaymentCommand(Guid SaleId, decimal Amount, Guid AdminUserId, string? Note, string? IdempotencyKey, Guid? ShiftId = null);

public interface IDebtStore
{
    Task<Sale?> GetSaleAsync(Guid saleId, CancellationToken cancellationToken = default);
    Task<decimal> PaidAsync(Guid saleId, CancellationToken cancellationToken = default);
    Task<DebtPayment?> GetByKeyAsync(Guid userId, string key, CancellationToken cancellationToken = default);
    Task AddAsync(DebtPayment payment, CancellationToken cancellationToken = default);
    Task<DebtSummary> ListAsync(string? status, string? search, CancellationToken cancellationToken = default);
    Task<DebtDetail?> GetAsync(Guid saleId, CancellationToken cancellationToken = default);
}

/// <summary>
/// The ledger of people who owe the venue for the unpaid part of an invoice, and the later payments against it.
/// Admin only. A payment is cash into the open shift's drawer, once, and never edited or deleted.
/// </summary>
public sealed class DebtsHandler
{
    private readonly IDebtStore _debts;
    private readonly IShiftRepository _shifts;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IAuditTrail _audit;

    public DebtsHandler(IDebtStore debts, IShiftRepository shifts, IUnitOfWork unitOfWork, IAuditTrail audit)
    {
        _debts = debts;
        _shifts = shifts;
        _unitOfWork = unitOfWork;
        _audit = audit;
    }

    public Task<DebtSummary> ListAsync(string? status, string? search, CancellationToken cancellationToken = default)
        => _debts.ListAsync(status, search, cancellationToken);

    public Task<DebtDetail?> GetAsync(Guid saleId, CancellationToken cancellationToken = default)
        => _debts.GetAsync(saleId, cancellationToken);

    public async Task<Result<DebtRow>> RecordPaymentAsync(RecordDebtPaymentCommand command, CancellationToken cancellationToken = default)
    {
        if (command.AdminUserId == Guid.Empty)
            return Result<DebtRow>.Failure("The acting user is required.");

        var key = string.IsNullOrWhiteSpace(command.IdempotencyKey) ? null : command.IdempotencyKey.Trim();
        if (key is not null && await _debts.GetByKeyAsync(command.AdminUserId, key, cancellationToken) is { } already)
        {
            // The same tap sent twice: answer with the debt as it is now, change nothing. A key reused for something else is refused.
            if (already.SaleId != command.SaleId || already.Amount != command.Amount)
                return Result<DebtRow>.Failure("This idempotency key was already used for a different debt payment.");
            var detail = await _debts.GetAsync(already.SaleId, cancellationToken);
            return detail is null ? Result<DebtRow>.Failure("Debt was not found.") : Result<DebtRow>.Success(detail.Debt);
        }

        var sale = await _debts.GetSaleAsync(command.SaleId, cancellationToken);
        if (sale is null || sale.DebtAmount <= 0)
            return Result<DebtRow>.Failure("Debt was not found.");
        var open = await _shifts.GetOpenShiftsWithCashAsync(cancellationToken);
        var pick = command.ShiftId is { } wanted ? open.Where(x => x.Id == wanted).ToList() : open.ToList();
        if (pick.Count != 1)
            return Result<DebtRow>.Failure("A debt payment goes into the drawer and needs exactly one open shift. Open a shift first.");
        var shift = pick[0];
        var remaining = sale.DebtRemaining;

        try
        {
            sale.ApplyDebtPayment(command.Amount);
            var paymentId = Guid.NewGuid();
            var movement = shift.RecordCash(
                CashTransactionType.DebtPayment,
                CashDirection.In,
                command.Amount,
                command.AdminUserId,
                reason: $"سداد دين {sale.DebtCustomerName} فاتورة {sale.InvoiceNumber}",
                category: "Debt",
                sourceType: nameof(DebtPayment),
                sourceId: paymentId,
                idempotencyKey: $"debt-payment:{paymentId}");

            var payment = DebtPayment.Record(sale.Id, command.Amount, shift.Id, movement.Id, command.AdminUserId, command.Note, key);
            await _debts.AddAsync(payment, cancellationToken);

            _audit.Record(
                command.AdminUserId,
                "Debt.PaymentRecorded",
                "CustomerDebt",
                sale.Id.ToString(),
                JsonSerializer.Serialize(new
                {
                    sale.InvoiceNumber,
                    customer = sale.DebtCustomerName,
                    amount = command.Amount,
                    remainingAfter = remaining - command.Amount,
                    shiftId = shift.Id
                }));

            await _unitOfWork.SaveChangesAsync(cancellationToken);
        }
        catch (BusinessRuleValidationException ex)
        {
            return Result<DebtRow>.Failure(ex.Message);
        }
        catch (PersistenceConflictException)
        {
            return Result<DebtRow>.Failure("This payment conflicts with an existing record. Refresh the data and try again.");
        }

        var after = await _debts.GetAsync(sale.Id, cancellationToken);
        return after is null ? Result<DebtRow>.Failure("Debt was not found.") : Result<DebtRow>.Success(after.Debt);
    }
}
