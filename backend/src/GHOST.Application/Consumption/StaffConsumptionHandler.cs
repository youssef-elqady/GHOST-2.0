using GHOST.Application.Abstractions.Persistence;
using GHOST.Application.Sales;
using GHOST.Application.Common.Result;
using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Domain.Exceptions;
using GHOST.Domain.Common;

using GHOST.Application.Inventory;
namespace GHOST.Application.Consumption;

public sealed record RecordConsumptionCommand(
    Guid ActorUserId,
    Guid StaffUserId,
    Guid ProductId,
    decimal Quantity,
    DateTimeOffset? TakenAt,
    string? Note,
    string? IdempotencyKey = null);

public sealed record ReverseConsumptionCommand(Guid ActorUserId, Guid ConsumptionId, string? Reason);

/// <summary>
/// Goods taken by a named person who is not staff (the owner's children, 11 Dec 2026). The amount is charged to the debt
/// recorded on that person, at the shelf price - there is no staff price for them.
/// </summary>
public sealed record RecordPersonConsumptionCommand(
    Guid ActorUserId,
    Guid ManualDebtId,
    Guid ProductId,
    decimal Quantity,
    DateTimeOffset? TakenAt,
    string? Note,
    string? IdempotencyKey = null);

public sealed record ConsumptionSnapshot(
    Guid Id,
    Guid? StaffUserId,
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
    private readonly IStockWriteGate _gate;
    private readonly IWriteTransaction _tx;
    private readonly GHOST.Application.Catalog.ICatalogStore? _catalog;

    public StaffConsumptionHandler(IProductRepository products, IMoneyLedgerRepository ledger, IShiftRepository shifts, IUnitOfWork unitOfWork,
        IStockWriteGate stockWriteGate, GHOST.Application.Abstractions.Auditing.IAuditTrail? audit = null,
        IWriteTransaction? writeTransaction = null, GHOST.Application.Catalog.ICatalogStore? catalog = null)
    {
        _gate = stockWriteGate;
        _tx = writeTransaction ?? NoWriteTransaction.Instance;
        _catalog = catalog;
        _products = products;
        _ledger = ledger;
        _shifts = shifts;
        _unitOfWork = unitOfWork;
        _audit = audit;
    }

    public async Task<Result<ConsumptionSnapshot>> RecordAsync(RecordConsumptionCommand command, CancellationToken cancellationToken = default)
    {
        // Same lock order as a sale (Products by ascending Id, the drink and its ingredients in one pass), so a staff drink and a sale
        // cannot read the same ingredient stock at once and overwrite each other.
        await _tx.BeginAsync(cancellationToken);
        try
        {
            var gate = await _gate.EnterAsync(StockWriteKind.Movement, cancellationToken);
            if (!gate.Acquired)
                return Result<ConsumptionSnapshot>.Failure(gate.Error!);

            return await RecordLockedAsync(command, cancellationToken);
        }
        finally
        {
            await _tx.RollbackAsync();
        }
    }

    private async Task<Result<ConsumptionSnapshot>> RecordLockedAsync(RecordConsumptionCommand command, CancellationToken cancellationToken)
    {
        // Owner, 6 Dec 2026: a recipe deducts nothing until the venue approves it, so a staff take reads the same
        // approved view a sale does (SaleHandler.cs:371). Reading every recipe here was the one path that broke the rule:
        // a draft deducted its ingredients when staff took the drink, and cost the shop nothing when a customer bought it.
        var recipes = _catalog is null ? Array.Empty<RecipeLine>() : (IReadOnlyList<RecipeLine>)await _catalog.GetApprovedRecipesAsync(new[] { command.ProductId }, cancellationToken);
        // A mixed cup names other drinks, so what really leaves the shelf is only known after walking every level down
        // to ingredients - the same expansion a sale does (SaleHandler.cs:377). Reading the direct lines alone skipped
        // everything a sub-drink is made of, which made a staff take cost less than the sale of the same drink.
        Func<IReadOnlyCollection<Guid>, CancellationToken, Task<IReadOnlyList<RecipeLine>>> loadRecipes =
            _catalog is null
                ? (_, _) => Task.FromResult<IReadOnlyList<RecipeLine>>(Array.Empty<RecipeLine>())
                : (productIds, ct) => _catalog.GetApprovedRecipesAsync(productIds, ct);
        // Two expansions, each mirroring the sale exactly: the sale consumes the expansion of the quantity sold
        // (SaleHandler.cs:377) and prices the line from the expansion of one serving (SaleHandler.cs:522). One expansion
        // for both would round the leaf twice and drift the stock by a thousandth per unit taken; expanding once and
        // dividing would put the stored unit cost up to 0.0001 away from the sale's snapshot.
        var perServing = recipes.Count == 0
            ? new Dictionary<Guid, decimal>()
            : (await RecipeExpansion.ToIngredientsAsync(new Dictionary<Guid, decimal> { [command.ProductId] = 1m }, loadRecipes, cancellationToken)).ToDictionary(pair => pair.Key, pair => pair.Value);
        var takeLeaves = recipes.Count == 0
            ? new Dictionary<Guid, decimal>()
            : (await RecipeExpansion.ToIngredientsAsync(new Dictionary<Guid, decimal> { [command.ProductId] = command.Quantity }, loadRecipes, cancellationToken)).ToDictionary(pair => pair.Key, pair => pair.Value);
        await _tx.LockProductsAsync(perServing.Keys.Concat(takeLeaves.Keys).Append(command.ProductId).Distinct().ToList(), cancellationToken);
        if (!await _ledger.StaffExistsAsync(command.StaffUserId, cancellationToken))
            return Result<ConsumptionSnapshot>.Failure("Staff member not found.");

        var product = await _products.GetAsync(command.ProductId, cancellationToken);
        if (product is null)
            return Result<ConsumptionSnapshot>.Failure("Product not found.");

        // Same key means the same take: a double tap or a retry after a timeout gets the first row back, never a second charge.
        // The lookup result is assigned before it is tested, so a mutant on the test still compiles and can be judged.
        var already = string.IsNullOrWhiteSpace(command.IdempotencyKey)
            ? null
            : await _ledger.GetConsumptionByKeyAsync(command.IdempotencyKey, cancellationToken);
        if (already is not null)
            return Result<ConsumptionSnapshot>.Success(new ConsumptionSnapshot(
                already.Id, already.StaffUserId, already.ProductId, already.Quantity, already.UnitPrice, already.Amount, already.Cost, product.StockQuantity));

        // Charge the person the shift they are on right now, when they have one open.
        var open = await _shifts.GetOpenShiftsForUserWithCashAsync(command.StaffUserId, cancellationToken);
        var shiftId = open.Count == 1 ? open[0].Id : (Guid?)null;

        StaffConsumption entry;
        try
        {
            var price = product.StaffPrice ?? product.SalePrice;
            if (price <= 0)
                return Result<ConsumptionSnapshot>.Failure("This product has no price, so it cannot be charged to a staff member. Ask the Admin to set its price.");
            // A drink made from a recipe costs the shop its ingredients (same rule as a sale); anything else costs its own
            // average cost. The cost is read from the same leaves the sale prices from (SaleHandler.cs:522), so a cup that
            // names another drink is not charged as if the sub-drink were free.
            var ingredientIds = perServing.Keys.Concat(takeLeaves.Keys).Distinct().ToList();
            var ingredients = ingredientIds.Count == 0 ? new Dictionary<Guid, Product>() : (await _products.GetManyAsync(ingredientIds, cancellationToken)).ToDictionary(p => p.Id);
            var unitCost = perServing.Count == 0
                ? product.AvgCost
                : decimal.Round(perServing.Sum(leaf => LeafCost(leaf, ingredients)), 4, MidpointRounding.AwayFromZero);

            // A leaf the catalogue does not hold costs nothing, exactly as the inline form did. As its own function the
            // local is assigned before it is read, so the mutation run can judge this branch instead of dropping it.
            static decimal LeafCost(KeyValuePair<Guid, decimal> leaf, Dictionary<Guid, Product> byId)
            {
                byId.TryGetValue(leaf.Key, out var ing);
                return ing is null ? 0m : leaf.Value * ing.AvgCost;
            }
            entry = StaffConsumption.Record(
                command.StaffUserId,
                product.Id,
                command.Quantity,
                price,
                unitCost,
                command.TakenAt ?? GhostClock.UtcNow,
                command.ActorUserId,
                shiftId,
                command.Note,
                command.IdempotencyKey);

            // Same predicate as a sale (Sale.cs:310): only a product that tracks stock and is not made from a recipe moves
            // its own row. A made drink's row is not a balance, and a product that does not track stock has none.
            if (product.TrackStock && recipes.Count == 0)
                product.ApplyMovement(
                    StockMovementType.StaffConsumption,
                    command.Quantity,
                    command.ActorUserId,
                    "Staff consumption",
                    shiftId: shiftId,
                    sourceType: nameof(StaffConsumption),
                    sourceId: entry.Id);
            // Ingredient stock may go below zero (sell and flag), exactly as for a sale. A product that is also sold on
            // its own (a can poured into a drink) is consumed by a recipe the same way, but it may not go negative: the
            // same rule as SaleHandler.ConsumeRecipesAsync, which this loop has to match or a staff take costs less than
            // the sale of the same drink.
            foreach (var leaf in takeLeaves)
            {
                var ingredientId = leaf.Key;
                // The expansion already rounded the total for this take; rounding again here would undo that.
                var quantity = leaf.Value;
                // Assigned before it is tested, so a mutant that removes the test still compiles and can be judged
                // (option B, owner 8 Dec 2026). The dictionary never holds a null product, so a miss and a null are the
                // same case and the outcome is unchanged.
                ingredients.TryGetValue(ingredientId, out var ingredient);
                if (quantity <= 0 || ingredient is null)
                    continue;
                if (!ingredient.IsIngredient && !ingredient.IsSellable)
                    continue;
                if (!ingredient.IsIngredient && ingredient.TrackStock && ingredient.StockQuantity < quantity)
                    throw new BusinessRuleValidationException(
                        $"Insufficient stock for '{ingredient.Name}'. Available: {ingredient.StockQuantity:N3}; needed by the recipe: {quantity:N3}. Add stock, then retry.");
                ingredient.ConsumeForRecipe(quantity, command.ActorUserId, "Staff consumption", shiftId, nameof(StaffConsumption), entry.Id);
            }
        }
        catch (BusinessRuleValidationException ex)
        {
            return Result<ConsumptionSnapshot>.Failure(ex.Message);
        }

        _audit?.Record(command.ActorUserId, "StaffConsumption.Recorded", "StaffConsumption", entry.Id.ToString(),
            System.Text.Json.JsonSerializer.Serialize(new { entry.StaffUserId, entry.ProductId, entry.Quantity, entry.Amount }));
        await _ledger.AddConsumptionAsync(entry, cancellationToken);
        await _unitOfWork.SaveChangesAsync(cancellationToken);
        await _tx.CommitAsync(cancellationToken);

        return Result<ConsumptionSnapshot>.Success(new ConsumptionSnapshot(
            entry.Id, entry.StaffUserId, entry.ProductId, entry.Quantity, entry.UnitPrice, entry.Amount, entry.Cost, product.StockQuantity));
    }

    /// <summary>
    /// Records goods a named person who is not staff took (the owner's children, 11 Dec 2026). It keeps exactly the stock
    /// rules of <see cref="RecordLockedAsync"/> - a recipe deducts its ingredients, a made drink's own row is not a balance,
    /// a product that does not track stock moves nothing, and the shop's cost is kept so profit stays honest - and charges
    /// the shelf price to the debt on that person. A change to those rules must land in both methods.
    /// </summary>
    public async Task<Result<ConsumptionSnapshot>> RecordForPersonAsync(RecordPersonConsumptionCommand command, CancellationToken cancellationToken = default)
    {
        if (command.ManualDebtId == Guid.Empty)
            return Result<ConsumptionSnapshot>.Failure("The record this take is charged to is required.");

        await _tx.BeginAsync(cancellationToken);
        try
        {
            var gate = await _gate.EnterAsync(StockWriteKind.Movement, cancellationToken);
            if (!gate.Acquired)
                return Result<ConsumptionSnapshot>.Failure(gate.Error!);

            return await RecordForPersonLockedAsync(command, cancellationToken);
        }
        finally
        {
            await _tx.RollbackAsync();
        }
    }

    private async Task<Result<ConsumptionSnapshot>> RecordForPersonLockedAsync(RecordPersonConsumptionCommand command, CancellationToken cancellationToken)
    {
        var recipes = _catalog is null ? Array.Empty<RecipeLine>() : (IReadOnlyList<RecipeLine>)await _catalog.GetApprovedRecipesAsync(new[] { command.ProductId }, cancellationToken);
        Func<IReadOnlyCollection<Guid>, CancellationToken, Task<IReadOnlyList<RecipeLine>>> loadRecipes =
            _catalog is null
                ? (_, _) => Task.FromResult<IReadOnlyList<RecipeLine>>(Array.Empty<RecipeLine>())
                : (productIds, ct) => _catalog.GetApprovedRecipesAsync(productIds, ct);
        var perServing = recipes.Count == 0
            ? new Dictionary<Guid, decimal>()
            : (await RecipeExpansion.ToIngredientsAsync(new Dictionary<Guid, decimal> { [command.ProductId] = 1m }, loadRecipes, cancellationToken)).ToDictionary(pair => pair.Key, pair => pair.Value);
        var takeLeaves = recipes.Count == 0
            ? new Dictionary<Guid, decimal>()
            : (await RecipeExpansion.ToIngredientsAsync(new Dictionary<Guid, decimal> { [command.ProductId] = command.Quantity }, loadRecipes, cancellationToken)).ToDictionary(pair => pair.Key, pair => pair.Value);
        await _tx.LockProductsAsync(perServing.Keys.Concat(takeLeaves.Keys).Append(command.ProductId).Distinct().ToList(), cancellationToken);

        var product = await _products.GetAsync(command.ProductId, cancellationToken);
        if (product is null)
            return Result<ConsumptionSnapshot>.Failure("Product not found.");

        var already = string.IsNullOrWhiteSpace(command.IdempotencyKey)
            ? null
            : await _ledger.GetConsumptionByKeyAsync(command.IdempotencyKey, cancellationToken);
        if (already is not null)
            return Result<ConsumptionSnapshot>.Success(new ConsumptionSnapshot(
                already.Id, already.StaffUserId, already.ProductId, already.Quantity, already.UnitPrice, already.Amount, already.Cost, product.StockQuantity));

        // The shift is recorded for the detail view (day, time, shift), never to move cash: goods are not cash.
        var open = await _shifts.GetOpenShiftsWithCashAsync(cancellationToken);
        var shiftId = open.Count == 1 ? open[0].Id : (Guid?)null;

        StaffConsumption entry;
        try
        {
            var price = product.SalePrice;
            if (price <= 0)
                return Result<ConsumptionSnapshot>.Failure("This product has no price, so it cannot be charged. Ask the Admin to set its price.");

            var ingredientIds = perServing.Keys.Concat(takeLeaves.Keys).Distinct().ToList();
            var ingredients = ingredientIds.Count == 0 ? new Dictionary<Guid, Product>() : (await _products.GetManyAsync(ingredientIds, cancellationToken)).ToDictionary(p => p.Id);
            var unitCost = perServing.Count == 0
                ? product.AvgCost
                : decimal.Round(perServing.Sum(leaf => LeafCost(leaf, ingredients)), 4, MidpointRounding.AwayFromZero);

            static decimal LeafCost(KeyValuePair<Guid, decimal> leaf, Dictionary<Guid, Product> byId)
            {
                byId.TryGetValue(leaf.Key, out var ing);
                return ing is null ? 0m : leaf.Value * ing.AvgCost;
            }

            entry = StaffConsumption.RecordForPerson(
                command.ManualDebtId,
                product.Id,
                command.Quantity,
                price,
                unitCost,
                command.TakenAt ?? GhostClock.UtcNow,
                command.ActorUserId,
                shiftId,
                command.Note,
                command.IdempotencyKey);

            if (product.TrackStock && recipes.Count == 0)
                product.ApplyMovement(
                    StockMovementType.StaffConsumption,
                    command.Quantity,
                    command.ActorUserId,
                    "شيل للولد",
                    shiftId: shiftId,
                    sourceType: nameof(StaffConsumption),
                    sourceId: entry.Id);

            foreach (var leaf in takeLeaves)
            {
                var ingredientId = leaf.Key;
                var quantity = leaf.Value;
                // Assigned before it is tested, so a mutant that removes the test still compiles and can be judged
                // (option B, owner 8 Dec 2026). The dictionary never holds a null product, so a miss and a null are the
                // same case and the outcome is unchanged.
                ingredients.TryGetValue(ingredientId, out var ingredient);
                if (quantity <= 0 || ingredient is null)
                    continue;
                if (!ingredient.IsIngredient && !ingredient.IsSellable)
                    continue;
                if (!ingredient.IsIngredient && ingredient.TrackStock && ingredient.StockQuantity < quantity)
                    throw new BusinessRuleValidationException(
                        $"Insufficient stock for '{ingredient.Name}'. Available: {ingredient.StockQuantity:N3}; needed by the recipe: {quantity:N3}. Add stock, then retry.");
                ingredient.ConsumeForRecipe(quantity, command.ActorUserId, "شيل للولد", shiftId, nameof(StaffConsumption), entry.Id);
            }
        }
        catch (BusinessRuleValidationException ex)
        {
            return Result<ConsumptionSnapshot>.Failure(ex.Message);
        }

        _audit?.Record(command.ActorUserId, "StaffConsumption.PersonRecorded", "StaffConsumption", entry.Id.ToString(),
            System.Text.Json.JsonSerializer.Serialize(new { entry.ManualDebtId, entry.ProductId, entry.Quantity, entry.Amount }));
        await _ledger.AddConsumptionAsync(entry, cancellationToken);
        await _unitOfWork.SaveChangesAsync(cancellationToken);
        await _tx.CommitAsync(cancellationToken);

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

        // What this entry really moved (by its stock movements, not by today's recipe, which may have changed since).
        var movements = (await _products.GetMovementsBySourceAsync(nameof(StaffConsumption), original.Id, cancellationToken)).ToList();
        var taken = movements.Where(m => m.Type == StockMovementType.RecipeConsumption).ToList();
        // A take moves the product's own row only when the product has no recipe (RecordLockedAsync). The reversal may
        // only put that row back when the take moved it: a made drink's row is not a stock balance, so adding the
        // quantity back to it invented stock that no purchase ever brought in.
        var productRowMoved = movements.Any(m => m.Type == StockMovementType.StaffConsumption && m.ProductId == original.ProductId);
        await _tx.BeginAsync(cancellationToken);
        try
        {
            var gate = await _gate.EnterAsync(StockWriteKind.Movement, cancellationToken);
            if (!gate.Acquired)
                return Result<ConsumptionSnapshot>.Failure(gate.Error!);

            return await ReverseLockedAsync(command, original, taken, productRowMoved, cancellationToken);
        }
        finally
        {
            await _tx.RollbackAsync();
        }
    }

    private async Task<Result<ConsumptionSnapshot>> ReverseLockedAsync(ReverseConsumptionCommand command, StaffConsumption original, IReadOnlyList<StockMovement> taken, bool productRowMoved, CancellationToken cancellationToken)
    {
        await _tx.LockProductsAsync(taken.Select(m => m.ProductId).Append(original.ProductId).Distinct().ToList(), cancellationToken);
        var product = await _products.GetAsync(original.ProductId, cancellationToken);
        if (product is null)
            return Result<ConsumptionSnapshot>.Failure("Product not found.");

        var reversal = StaffConsumption.Reverse(original, command.ActorUserId, command.Reason);
        if (productRowMoved)
        {
            product.ApplyMovement(
                StockMovementType.StaffConsumptionReversal,
                original.Quantity,
                command.ActorUserId,
                reversal.Note ?? "عكس استهلاك ستاف",
                sourceType: nameof(StaffConsumption),
                sourceId: reversal.Id);
        }

        // Putting an ingredient back is the correction of a wrong entry, not a refund: it returns exactly what that entry took.
        if (taken.Count > 0)
        {
            var back = (await _products.GetManyAsync(taken.Select(m => m.ProductId).Distinct().ToList(), cancellationToken)).ToDictionary(p => p.Id);
            foreach (var movement in taken)
                if (back.TryGetValue(movement.ProductId, out var ingredient) && ingredient.TrackStock)
                    ingredient.ApplyMovement(StockMovementType.StaffConsumptionReversal, Math.Abs(movement.QtyDelta), command.ActorUserId,
                        reversal.Note ?? "عكس استهلاك ستاف", sourceType: nameof(StaffConsumption), sourceId: reversal.Id);
        }

        await _ledger.AddConsumptionAsync(reversal, cancellationToken);
        try
        {
            await _unitOfWork.SaveChangesAsync(cancellationToken);
            await _tx.CommitAsync(cancellationToken);
        }
        catch (GHOST.Application.Common.Exceptions.PersistenceConflictException)
        {
            return Result<ConsumptionSnapshot>.Failure("This entry is already reversed.");
        }

        return Result<ConsumptionSnapshot>.Success(new ConsumptionSnapshot(
            reversal.Id, reversal.StaffUserId, reversal.ProductId, reversal.Quantity, reversal.UnitPrice, reversal.Amount, reversal.Cost, product.StockQuantity));
    }
}
