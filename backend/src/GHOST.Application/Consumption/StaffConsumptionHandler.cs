using GHOST.Application.Abstractions.Persistence;
using GHOST.Application.Common.Result;
using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Domain.Exceptions;

namespace GHOST.Application.Consumption;

public sealed record RecordConsumptionCommand(
    Guid ActorUserId,
    Guid StaffUserId,
    Guid ProductId,
    decimal Quantity,
    DateTimeOffset? TakenAt,
    string? Note);

public sealed record ReverseConsumptionCommand(Guid ActorUserId, Guid ConsumptionId, string? Reason);

public sealed record ConsumptionSnapshot(
    Guid Id,
    Guid StaffUserId,
    Guid ProductId,
    decimal Quantity,
    decimal UnitPrice,
    decimal Amount,
    decimal Cost,
    decimal StockAfter);

/// <summary>
/// What staff take for themselves. Stock drops at once, the amount is charged to the person at their price, and the shop's
/// cost is kept so profit shows the truth. Reversal puts the stock back and cancels the charge.
/// </summary>
public sealed class StaffConsumptionHandler
{
    private readonly IProductRepository _products;
    private readonly IMoneyLedgerRepository _ledger;
    private readonly IShiftRepository _shifts;
    private readonly IUnitOfWork _unitOfWork;
    private readonly GHOST.Application.Abstractions.Auditing.IAuditTrail? _audit;

    public StaffConsumptionHandler(IProductRepository products, IMoneyLedgerRepository ledger, IShiftRepository shifts, IUnitOfWork unitOfWork, GHOST.Application.Abstractions.Auditing.IAuditTrail? audit = null)
    {
        _products = products;
        _ledger = ledger;
        _shifts = shifts;
        _unitOfWork = unitOfWork;
        _audit = audit;
    }

    public async Task<Result<ConsumptionSnapshot>> RecordAsync(RecordConsumptionCommand command, CancellationToken cancellationToken = default)
    {
        if (!await _ledger.StaffExistsAsync(command.StaffUserId, cancellationToken))
            return Result<ConsumptionSnapshot>.Failure("Staff member not found.");

        var product = await _products.GetAsync(command.ProductId, cancellationToken);
        if (product is null)
            return Result<ConsumptionSnapshot>.Failure("Product not found.");

        // Charge the person the shift they are on right now, when they have one open.
        var open = await _shifts.GetOpenShiftsForUserWithCashAsync(command.StaffUserId, cancellationToken);
        var shiftId = open.Count == 1 ? open[0].Id : (Guid?)null;

        StaffConsumption entry;
        try
        {
            var price = product.StaffPrice ?? product.SalePrice;
            if (price <= 0)
                return Result<ConsumptionSnapshot>.Failure("This product has no price, so it cannot be charged to a staff member. Ask the Admin to set its price.");
            entry = StaffConsumption.Record(
                command.StaffUserId,
                product.Id,
                command.Quantity,
                price,
                product.AvgCost,
                command.TakenAt ?? DateTimeOffset.UtcNow,
                command.ActorUserId,
                shiftId,
                command.Note);

            product.ApplyMovement(
                StockMovementType.StaffConsumption,
                command.Quantity,
                command.ActorUserId,
                "Staff consumption",
                shiftId: shiftId,
                sourceType: nameof(StaffConsumption),
                sourceId: entry.Id);
        }
        catch (BusinessRuleValidationException ex)
        {
            return Result<ConsumptionSnapshot>.Failure(ex.Message);
        }

        _audit?.Record(command.ActorUserId, "StaffConsumption.Recorded", "StaffConsumption", entry.Id.ToString(),
            System.Text.Json.JsonSerializer.Serialize(new { entry.StaffUserId, entry.ProductId, entry.Quantity, entry.Amount }));
        await _ledger.AddConsumptionAsync(entry, cancellationToken);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return Result<ConsumptionSnapshot>.Success(new ConsumptionSnapshot(
            entry.Id, entry.StaffUserId, entry.ProductId, entry.Quantity, entry.UnitPrice, entry.Amount, entry.Cost, product.StockQuantity));
    }

    public async Task<Result<ConsumptionSnapshot>> ReverseAsync(ReverseConsumptionCommand command, CancellationToken cancellationToken = default)
    {
        var original = await _ledger.GetConsumptionAsync(command.ConsumptionId, cancellationToken);
        if (original is null)
            return Result<ConsumptionSnapshot>.Failure("Consumption not found.");
        if (original.IsReversal)
            return Result<ConsumptionSnapshot>.Failure("A reversal cannot itself be reversed.");
        if (await _ledger.ConsumptionAlreadyReversedAsync(original.Id, cancellationToken))
            return Result<ConsumptionSnapshot>.Failure("This consumption is already reversed.");

        var product = await _products.GetAsync(original.ProductId, cancellationToken);
        if (product is null)
            return Result<ConsumptionSnapshot>.Failure("Product not found.");

        var reversal = StaffConsumption.Reverse(original, command.ActorUserId, command.Reason);
        if (product.TrackStock)
        {
            product.ApplyMovement(
                StockMovementType.StaffConsumptionReversal,
                original.Quantity,
                command.ActorUserId,
                reversal.Note ?? "عكس استهلاك ستاف",
                sourceType: nameof(StaffConsumption),
                sourceId: reversal.Id);
        }

        await _ledger.AddConsumptionAsync(reversal, cancellationToken);
        try
        {
            await _unitOfWork.SaveChangesAsync(cancellationToken);
        }
        catch (GHOST.Application.Common.Exceptions.PersistenceConflictException)
        {
            return Result<ConsumptionSnapshot>.Failure("This entry is already reversed.");
        }

        return Result<ConsumptionSnapshot>.Success(new ConsumptionSnapshot(
            reversal.Id, reversal.StaffUserId, reversal.ProductId, reversal.Quantity, reversal.UnitPrice, reversal.Amount, reversal.Cost, product.StockQuantity));
    }
}
