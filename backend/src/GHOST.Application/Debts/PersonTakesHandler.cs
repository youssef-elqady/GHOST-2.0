using System.Text.Json;
using GHOST.Application.Abstractions.Auditing;
using GHOST.Application.Abstractions.Persistence;
using GHOST.Application.Common.Result;
using GHOST.Application.Consumption;
using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Domain.Exceptions;

namespace GHOST.Application.Debts;

/// <summary>Cash a named person who is not staff took from the drawer (the owner's children, 11 Dec 2026).</summary>
public sealed record RecordCashTakeCommand(
    Guid ActorUserId,
    Guid? CustomerId,
    string? Name,
    decimal Amount,
    string? Note,
    string? IdempotencyKey);

/// <summary>Goods a named person who is not staff took from the shelf.</summary>
public sealed record RecordGoodsTakeCommand(
    Guid ActorUserId,
    Guid? CustomerId,
    string? Name,
    Guid ProductId,
    decimal Quantity,
    string? Note,
    string? IdempotencyKey);

public sealed record PersonTakeResult(Guid DebtId, string Name, decimal Amount, Guid? ConsumptionId);

/// <summary>
/// What the owner's children take, recorded on their own name (owner, 11 Dec 2026, 4:38 and 4:39). They are not staff,
/// have no staff account and no salary: what they take is an expense recorded against them, on the same manual-debt
/// ledger the venue already uses, and their father - the owner - settles it. Cash leaves the open drawer so the drawer
/// still matches at close, and goods leave the shelf at their shelf price; both are charged to one debt per take, which
/// is the line the by-name screen shows.
/// </summary>
public sealed class PersonTakesHandler
{
    private readonly ManualDebtsHandler _debts;
    private readonly StaffConsumptionHandler _consumptions;
    private readonly IProductRepository _products;
    private readonly IShiftRepository _shifts;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IAuditTrail _audit;

    public PersonTakesHandler(
        ManualDebtsHandler debts,
        StaffConsumptionHandler consumptions,
        IProductRepository products,
        IShiftRepository shifts,
        IUnitOfWork unitOfWork,
        IAuditTrail audit)
    {
        _debts = debts;
        _consumptions = consumptions;
        _products = products;
        _shifts = shifts;
        _unitOfWork = unitOfWork;
        _audit = audit;
    }

    public async Task<Result<PersonTakeResult>> RecordCashAsync(RecordCashTakeCommand command, CancellationToken cancellationToken = default)
    {
        if (command.ActorUserId == Guid.Empty)
            return Result<PersonTakeResult>.Failure("The acting user is required.");
        if (command.Amount <= 0)
            return Result<PersonTakeResult>.Failure("The amount must be greater than zero.");

        var open = await _shifts.GetOpenShiftsWithCashAsync(cancellationToken);
        if (open.Count == 0)
            return Result<PersonTakeResult>.Failure("Cash taken from the drawer needs an open shift. Open a shift first.");
        if (open.Count > 1)
            return Result<PersonTakeResult>.Failure("More than one shift is open. Close the extra shift first.");

        var shift = open[0];
        try
        {
            // Checked before the debt exists, so a drawer that cannot cover it leaves nothing behind.
            shift.EnsureCashCanBeRecorded(
                CashTransactionType.Withdrawal, CashDirection.Out, command.Amount, command.ActorUserId,
                "سحب من الدرج", "ManualDebt");
        }
        catch (BusinessRuleValidationException exception)
        {
            return Result<PersonTakeResult>.Failure(exception.Message);
        }

        var reason = string.IsNullOrWhiteSpace(command.Note) ? "سحب كاش" : command.Note.Trim();
        var created = await _debts.CreateDebtAsync(
            new RecordManualDebtCommand(command.Name ?? string.Empty, command.CustomerId, null, command.Amount, reason, command.ActorUserId, command.IdempotencyKey),
            cancellationToken);
        if (!created.IsSuccess)
            return Result<PersonTakeResult>.Failure(created.Error!);

        var debt = created.Value!;
        try
        {
            shift.RecordCash(
                CashTransactionType.Withdrawal, CashDirection.Out, command.Amount, command.ActorUserId,
                $"سحب {debt.DebtorName}", "ManualDebt",
                sourceType: nameof(ManualDebt), sourceId: debt.Id,
                idempotencyKey: string.IsNullOrWhiteSpace(command.IdempotencyKey) ? null : $"take:{command.IdempotencyKey.Trim()}");
        }
        catch (BusinessRuleValidationException exception)
        {
            return Result<PersonTakeResult>.Failure(exception.Message);
        }

        _audit.Record(command.ActorUserId, "PersonTake.Cash", "ManualDebt", debt.Id.ToString(),
            JsonSerializer.Serialize(new { debt.DebtorName, command.Amount, shift = shift.Id }));
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return Result<PersonTakeResult>.Success(new PersonTakeResult(debt.Id, debt.DebtorName, debt.Amount, null));
    }

    public async Task<Result<PersonTakeResult>> RecordGoodsAsync(RecordGoodsTakeCommand command, CancellationToken cancellationToken = default)
    {
        if (command.ActorUserId == Guid.Empty)
            return Result<PersonTakeResult>.Failure("The acting user is required.");
        if (command.Quantity <= 0)
            return Result<PersonTakeResult>.Failure("Quantity must be greater than zero.");

        var product = await _products.GetAsync(command.ProductId, cancellationToken);
        if (product is null)
            return Result<PersonTakeResult>.Failure("Product not found.");
        if (product.SalePrice <= 0)
            return Result<PersonTakeResult>.Failure("This product has no price, so it cannot be charged. Ask the Admin to set its price.");

        var amount = decimal.Round(command.Quantity * product.SalePrice, 2, MidpointRounding.AwayFromZero);
        var reason = $"{product.Name} × {command.Quantity:N0}";
        if (!string.IsNullOrWhiteSpace(command.Note))
            reason = $"{reason} - {command.Note.Trim()}";

        var created = await _debts.CreateDebtAsync(
            new RecordManualDebtCommand(command.Name ?? string.Empty, command.CustomerId, null, amount, reason, command.ActorUserId, command.IdempotencyKey),
            cancellationToken);
        if (!created.IsSuccess)
            return Result<PersonTakeResult>.Failure(created.Error!);

        var debt = created.Value!;

        // The goods leave the shelf through the same path a staff take uses, charged to this debt instead of a salary.
        // It saves the debt with it, so the two land together or not at all.
        var recorded = await _consumptions.RecordForPersonAsync(
            new RecordPersonConsumptionCommand(
                command.ActorUserId, debt.Id, command.ProductId, command.Quantity, null, command.Note, command.IdempotencyKey),
            cancellationToken);
        if (!recorded.IsSuccess)
            return Result<PersonTakeResult>.Failure(recorded.Error!);

        _audit.Record(command.ActorUserId, "PersonTake.Goods", "ManualDebt", debt.Id.ToString(),
            JsonSerializer.Serialize(new { debt.DebtorName, command.ProductId, command.Quantity, amount }));

        return Result<PersonTakeResult>.Success(new PersonTakeResult(debt.Id, debt.DebtorName, debt.Amount, recorded.Value!.Id));
    }
}
