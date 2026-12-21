using System.Text.Json;
using GHOST.Application.Abstractions.Auditing;
using GHOST.Application.Abstractions.Persistence;
using GHOST.Application.Common.Exceptions;
using GHOST.Application.Common.Result;
using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Domain.Exceptions;

namespace GHOST.Application.Inventory;

public sealed record CreateProductCommand(
    Guid ActorUserId,
    bool ActorIsAdmin,
    string Name,
    string? Barcode,
    string? Sku,
    string Category,
    string Unit,
    decimal? SalePrice,
    decimal? MinStock,
    decimal? WarningStock,
    bool TrackStock);

public sealed record ProductDto(
    Guid Id,
    string Name,
    string? Barcode,
    string? Sku,
    string Category,
    string Unit,
    decimal SalePrice,
    decimal AvgCost,
    decimal StockQuantity,
    decimal MinStock,
    decimal WarningStock,
    string Status,
    string StockLevel,
    bool TrackStock,
    decimal? StaffPrice = null,
    Guid? CreatedById = null,
    DateTimeOffset? CreatedAt = null,
    bool IsIngredient = false,
    string? PrepSteps = null,
    string? PackName = null,
    decimal? PackSize = null)
{
    /// <summary>Purchase cost is for the owner only: staff see zero.</summary>
    public ProductDto ForCaller(bool isAdmin) => isAdmin ? this : this with { AvgCost = 0m };
}

public sealed record StockMovementDto(
    Guid Id,
    string Type,
    decimal QtyDelta,
    decimal UnitCost,
    decimal BalanceAfter,
    Guid? ShiftId,
    Guid UserId,
    string Reason,
    DateTimeOffset CreatedAt,
    decimal CorrectedQuantity = 0m)
{
    /// <summary>Purchase cost is for the owner only: staff see zero.</summary>
    public StockMovementDto ForCaller(bool isAdmin) => isAdmin ? this : this with { UnitCost = 0m };
}

public sealed record AdjustStockCommand(
    Guid ProductId,
    Guid ActorUserId,
    Guid? ShiftId,
    StockMovementType Type,
    decimal Quantity,
    decimal? UnitCost,
    string? Reason);

/// <summary>
/// Product catalog and stock movements (SRS FR-30..36). Staff may quick-add a product
/// without a price (it stays PendingPricing); only an Admin can price or enable it.
/// Stock changes only through movements that record the actor and a reason.
/// </summary>
public sealed class InventoryHandler
{
    /// <summary>
    /// Movement types Staff may record (owner, 8 Dec 2026, option B): what happened to the goods - waste and expiry. A
    /// manual adjustment is the Admin's own correction of the count, so it stays with him; purchases go through the
    /// receipt flow. This is the list the handler enforces, not the screen's: the screen follows it, it does not decide.
    /// </summary>
    public static readonly StockMovementType[] StaffTypes =
    {
        StockMovementType.Waste,
        StockMovementType.Expired
    };

    private readonly IProductRepository _products;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IAuditTrail _audit;

    private readonly IStockWriteGate _gate;
    private readonly IWriteTransaction _tx;
    private readonly IRejectionAudit? _rejections;
    private readonly GHOST.Application.Catalog.ICatalogStore? _catalog;

    public InventoryHandler(IProductRepository products, IUnitOfWork unitOfWork, IAuditTrail audit, IStockWriteGate stockWriteGate,
        IWriteTransaction? writeTransaction = null, IRejectionAudit? rejections = null,
        GHOST.Application.Catalog.ICatalogStore? catalog = null)
    {
        _gate = stockWriteGate;
        _tx = writeTransaction ?? NoWriteTransaction.Instance;
        _catalog = catalog;
        _rejections = rejections;
        _products = products;
        _unitOfWork = unitOfWork;
        _audit = audit;
    }

    public async Task<Result<ProductDto>> CreateProductAsync(
        CreateProductCommand command,
        CancellationToken cancellationToken = default)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(command.Barcode) &&
                await _products.BarcodeExistsAsync(command.Barcode.Trim(), cancellationToken))
            {
                return Result<ProductDto>.Failure("A product with this barcode already exists.");
            }

            // One item, one row: a name the venue already has is refused before anything is written, and the refusal
            // names that item (DEF-1, 20 Dec 2026).
            var duplicateName = await _products.ExistingNameErrorAsync(command.Name, null, cancellationToken);
            if (duplicateName is not null)
                return Result<ProductDto>.Failure(duplicateName);

            Product product;
            if (command.ActorIsAdmin && command.SalePrice is not null)
            {
                product = Product.CreateActive(
                    command.Name, command.Barcode, command.Sku, command.Category, command.Unit,
                    command.SalePrice.Value, command.ActorUserId,
                    command.MinStock, command.WarningStock, command.TrackStock);
            }
            else
            {
                // Staff (or an Admin without a price) cannot create a sellable product.
                product = Product.CreatePendingPricing(
                    command.Name, command.Barcode, command.Category, command.Unit,
                    command.ActorUserId, command.TrackStock);
            }

            await _products.AddAsync(product, cancellationToken);
            _audit.Record(
                command.ActorUserId,
                "Product.Created",
                "Product",
                product.Id.ToString(),
                JsonSerializer.Serialize(new
                {
                    product.Name, product.Barcode, status = product.Status.ToString(),
                    product.Category, product.Unit, product.TrackStock, price = product.SalePrice
                }));

            await _unitOfWork.SaveChangesAsync(cancellationToken);
            return Result<ProductDto>.Success(ToDto(product));
        }
        catch (BusinessRuleValidationException exception)
        {
            return Result<ProductDto>.Failure(exception.Message);
        }
        catch (PersistenceConflictException exception)
        {
            return Result<ProductDto>.Failure(exception.Message);
        }
    }

    /// <summary>The price staff are charged when they take this product; null clears it back to the sale price.</summary>
    public async Task<Result<ProductDto>> SetStaffPriceAsync(
        Guid productId,
        Guid actorUserId,
        decimal? staffPrice,
        CancellationToken cancellationToken = default)
    {
        var product = await _products.GetAsync(productId, cancellationToken);
        if (product is null)
            return Result<ProductDto>.Failure("Product was not found.");

        try
        {
            var old = product.StaffPrice;
            product.SetStaffPrice(staffPrice, actorUserId);
            _audit.Record(
                actorUserId,
                "Product.StaffPriceSet",
                "Product",
                product.Id.ToString(),
                JsonSerializer.Serialize(new { old, @new = staffPrice }));

            await _unitOfWork.SaveChangesAsync(cancellationToken);
            return Result<ProductDto>.Success(ToDto(product));
        }
        catch (BusinessRuleValidationException exception)
        {
            return Result<ProductDto>.Failure(exception.Message);
        }
    }

    /// <summary>The drink's own preparation steps. Null or blank clears them, and the card falls back to the category text.</summary>
    public async Task<Result<ProductDto>> SetProductPrepStepsAsync(Guid id, string? steps, Guid actorUserId, CancellationToken cancellationToken = default)
    {
        if (actorUserId == Guid.Empty)
            return Result<ProductDto>.Failure("The acting user is required.");
        var product = await _products.GetAsync(id, cancellationToken);
        if (product is null)
            return Result<ProductDto>.Failure("The product was not found.");
        try
        {
            product.SetPrepSteps(steps);
            _audit.Record(actorUserId, "Product.PrepStepsSet", "Product", product.Id.ToString(), JsonSerializer.Serialize(new { product.Name, length = product.PrepSteps?.Length ?? 0 }));
            await _unitOfWork.SaveChangesAsync(cancellationToken);
            return Result<ProductDto>.Success(ToDto(product));
        }
        catch (BusinessRuleValidationException ex) { return Result<ProductDto>.Failure(ex.Message); }
        catch (PersistenceConflictException ex) { return Result<ProductDto>.Failure(ex.Message); }
    }

    public async Task<Result<ProductDto>> RenameProductAsync(Guid id, string? name, Guid actorUserId, CancellationToken cancellationToken = default)
    {
        if (actorUserId == Guid.Empty)
            return Result<ProductDto>.Failure("The acting user is required.");
        var product = await _products.GetAsync(id, cancellationToken);
        if (product is null)
            return Result<ProductDto>.Failure("The product was not found.");
        // Renaming onto another item's name would leave the venue with two rows for one item, so it is refused here too.
        var duplicateName = await _products.ExistingNameErrorAsync(name, id, cancellationToken);
        if (duplicateName is not null)
            return Result<ProductDto>.Failure(duplicateName);
        try
        {
            product.Rename(name ?? string.Empty);
            _audit.Record(actorUserId, "Product.Renamed", "Product", product.Id.ToString(), JsonSerializer.Serialize(new { product.Name }));
            await _unitOfWork.SaveChangesAsync(cancellationToken);
            return Result<ProductDto>.Success(ToDto(product));
        }
        catch (BusinessRuleValidationException ex) { return Result<ProductDto>.Failure(ex.Message); }
        catch (PersistenceConflictException ex) { return Result<ProductDto>.Failure(ex.Message); }
    }

    public async Task<Result<ProductDto>> SetPriceAsync(
        Guid productId,
        Guid actorUserId,
        decimal price,
        string? reason,
        CancellationToken cancellationToken = default)
    {
        var product = await _products.GetAsync(productId, cancellationToken);
        if (product is null)
            return Result<ProductDto>.Failure("Product was not found.");

        try
        {
            var old = product.SalePrice;
            product.SetSalePrice(price, actorUserId, reason);
            _audit.Record(
                actorUserId,
                "Product.PriceSet",
                "Product",
                product.Id.ToString(),
                JsonSerializer.Serialize(new { old, @new = price }));

            await _unitOfWork.SaveChangesAsync(cancellationToken);
            return Result<ProductDto>.Success(ToDto(product));
        }
        catch (BusinessRuleValidationException exception)
        {
            return Result<ProductDto>.Failure(exception.Message);
        }
        catch (PersistenceConflictException exception)
        {
            return Result<ProductDto>.Failure(exception.Message);
        }
    }

    public async Task<Result<ProductDto>> SetStatusAsync(
        Guid productId,
        Guid actorUserId,
        bool enabled,
        CancellationToken cancellationToken = default)
    {
        var product = await _products.GetAsync(productId, cancellationToken);
        if (product is null)
            return Result<ProductDto>.Failure("Product was not found.");

        try
        {
            if (enabled)
                product.Enable();
            else
                product.Disable();

            _audit.Record(
                actorUserId,
                enabled ? "Product.Enabled" : "Product.Disabled",
                "Product",
                product.Id.ToString(),
                null);

            await _unitOfWork.SaveChangesAsync(cancellationToken);
            return Result<ProductDto>.Success(ToDto(product));
        }
        catch (BusinessRuleValidationException exception)
        {
            return Result<ProductDto>.Failure(exception.Message);
        }
    }

    /// <summary>
    /// Starts or stops counting a product's own stock row (owner, 6 Dec 2026: the ready products each deduct one unit
    /// per sale, and the venue enters the opening balances itself). A made drink is refused: its recipe lines are what
    /// leave the shelf, so an own row would double-count. Re-running the same state is a no-op, so an import can ask
    /// again without writing audit noise. Nothing about the stock history changes either way.
    /// </summary>
    public async Task<Result<ProductDto>> SetTrackStockAsync(
        Guid productId,
        bool track,
        Guid actorUserId,
        CancellationToken cancellationToken = default)
    {
        var product = await _products.GetAsync(productId, cancellationToken);
        if (product is null)
            return Result<ProductDto>.Failure("Product was not found.");

        if (product.TrackStock == track)
            return Result<ProductDto>.Success(ToDto(product));

        if (track && _catalog is not null)
        {
            var recipes = await _catalog.GetRecipesAsync(new[] { productId }, cancellationToken);
            if (recipes.Count > 0)
                return Result<ProductDto>.Failure("A made item's ingredients are what leave the shelf, so it has no stock row of its own. Remove its recipe before tracking it.");
        }

        try
        {
            if (track)
            {
                product.StartTracking();
            }
            else
            {
                // The domain refuses to stop tracking a product a drink's recipe pours, so the fact is gathered here: an
                // approved recipe deducts on a real sale, a draft deducts nothing until the venue approves it.
                var poured = false;
                if (_catalog is not null)
                {
                    var drinks = (await _products.ListAsync(null, null, cancellationToken))
                        .Where(candidate => !candidate.IsIngredient)
                        .Select(candidate => candidate.Id)
                        .ToList();
                    if (drinks.Count > 0)
                        poured = (await _catalog.GetApprovedRecipesAsync(drinks, cancellationToken))
                            .Any(line => line.IngredientId == productId);
                }
                product.StopTracking(poured);
            }

            _audit.Record(
                actorUserId,
                track ? "Product.TrackStockEnabled" : "Product.TrackStockDisabled",
                "Product",
                product.Id.ToString(),
                null);

            await _unitOfWork.SaveChangesAsync(cancellationToken);
            return Result<ProductDto>.Success(ToDto(product));
        }
        catch (BusinessRuleValidationException exception)
        {
            return Result<ProductDto>.Failure(exception.Message);
        }
    }

    /// <summary>
    /// Owner, 6 Dec 2026: a ready product warns "قليل في المخزون" when its stock drops below its threshold (10 by default).
    /// The Admin may change that number per product. The warning band never sits below the critical line.
    /// </summary>
    public async Task<Result<ProductDto>> SetStockThresholdAsync(
        Guid productId,
        decimal minStock,
        Guid actorUserId,
        CancellationToken cancellationToken = default)
    {
        var product = await _products.GetAsync(productId, cancellationToken);
        if (product is null)
            return Result<ProductDto>.Failure("Product was not found.");

        try
        {
            var before = new { product.MinStock, product.WarningStock };
            product.SetStockThresholds(minStock, Math.Max(product.WarningStock, minStock));
            _audit.Record(
                actorUserId,
                "Product.StockThresholdSet",
                "Product",
                product.Id.ToString(),
                JsonSerializer.Serialize(new { before, after = new { product.MinStock, product.WarningStock } }));
            await _unitOfWork.SaveChangesAsync(cancellationToken);
            return Result<ProductDto>.Success(ToDto(product));
        }
        catch (BusinessRuleValidationException exception)
        {
            return Result<ProductDto>.Failure(exception.Message);
        }
    }

    public async Task<Result<StockMovementDto>> AdjustStockAsync(
        AdjustStockCommand command,
        bool actorIsAdmin,
        CancellationToken cancellationToken = default)
    {
        // One transaction, the shared stocktake gate, then the product row: the same order every other stock write keeps.
        await _tx.BeginAsync(cancellationToken);
        Result<StockMovementDto> result;
        try
        {
            var gate = await _gate.EnterAsync(StockWriteKind.Movement, cancellationToken);
            if (!gate.Acquired)
                return Result<StockMovementDto>.Failure(gate.Error!);

            result = await AdjustStockCoreAsync(command, actorIsAdmin, cancellationToken);
            if (result.IsSuccess)
                await _tx.CommitAsync(cancellationToken);
        }
        finally
        {
            await _tx.RollbackAsync();
        }

        if (!result.IsSuccess)
            await _rejections.RejectedAsync(command.ActorUserId, "Stock.AdjustRejected", "Product", command.ProductId, result.Error, cancellationToken);
        return result;
    }

    private async Task<Result<StockMovementDto>> AdjustStockCoreAsync(
        AdjustStockCommand command,
        bool actorIsAdmin,
        CancellationToken cancellationToken)
    {
        if (!actorIsAdmin && !StaffTypes.Contains(command.Type))
        {
            // A specific sentence for the one case a person will actually hit: a manual adjustment is not a thing that
            // happened to the goods, it is a correction of the books, and the owner keeps that with the Admin.
            return Result<StockMovementDto>.Failure(command.Type == StockMovementType.ManualAdjustment
                ? "A manual adjustment is the Admin's correction. Record what happened to the goods as waste or expired, or ask the Admin to adjust the count."
                : "Only an Admin can record this movement type.");
        }

        if (command.Type is StockMovementType.Sale or StockMovementType.SaleReturn
            or StockMovementType.RecipeConsumption or StockMovementType.StocktakeAdjustment)
        {
            return Result<StockMovementDto>.Failure(
                "This movement type is created by its own workflow, not manually.");
        }

        var product = await _products.GetAsync(command.ProductId, cancellationToken);
        if (product is null)
            return Result<StockMovementDto>.Failure("Product was not found.");

        try
        {
            await _tx.LockProductsAsync(new[] { product.Id }, cancellationToken);
            var movement = product.ApplyMovement(
                command.Type, command.Quantity, command.ActorUserId, command.Reason,
                command.ShiftId, command.UnitCost);

            _audit.Record(
                command.ActorUserId,
                "Stock.Adjusted",
                "Product",
                product.Id.ToString(),
                JsonSerializer.Serialize(new { type = command.Type.ToString(), movement.QtyDelta, movement.Reason }));

            await _unitOfWork.SaveChangesAsync(cancellationToken);
            return Result<StockMovementDto>.Success(ToDto(movement));
        }
        catch (BusinessRuleValidationException exception)
        {
            return Result<StockMovementDto>.Failure(exception.Message);
        }
        catch (PersistenceConflictException exception)
        {
            return Result<StockMovementDto>.Failure(exception.Message);
        }
    }

    public async Task<IReadOnlyList<ProductDto>> ListAsync(
        ProductStatus? status,
        string? search,
        CancellationToken cancellationToken = default,
        bool receivableOnly = false,
        bool includePendingPricing = false,
        bool includeIngredients = false)
    {
        var list = await _products.ListAsync(status, search, cancellationToken);
        // The POS shows a product that waits for its price as a greyed card ("بانتظار التسعير") instead of hiding it:
        // the menu the owner just loaded must be visible, and the card cannot be sold until it has a price.
        if (includePendingPricing && status == GHOST.Domain.Enums.ProductStatus.Active)
            list = (await _products.ListAsync(GHOST.Domain.Enums.ProductStatus.PendingPricing, search, cancellationToken)).Concat(list).ToList();
        // Ingredients live in their own module (owner, 3 Dec 23:57): the products list and the POS show sellable products
        // only, after both price states are merged so nothing slips back in. The intake screen asks for them explicitly,
        // because stock arrives as ingredients too.
        if (!includeIngredients)
            list = list.Where(p => !p.IsIngredient).ToList();
        if (!receivableOnly) return list.Select(ToDto).ToList();
        // What the intake screen may receive: everything except an item that is prepared from a recipe (a made drink).
        if (_catalog is null) return list.Select(ToDto).ToList();
        var recipes = await _catalog.GetRecipesAsync(list.Select(p => p.Id).ToList(), cancellationToken);
        var made = recipes.Select(r => r.ProductId).ToHashSet();
        return list.Where(p => !made.Contains(p.Id)).Select(ToDto).ToList();
    }

    /// <summary>The Admin sets how an item arrives: pack name and how many base units it holds (owner, 3 Dec 2026).</summary>
    public async Task<Result<ProductDto>> SetProductPackAsync(Guid productId, string? packName, decimal? packSize, Guid actorUserId,
        CancellationToken cancellationToken = default)
    {
        var product = await _products.GetAsync(productId, cancellationToken);
        if (product is null) return Result<ProductDto>.Failure("Product was not found.");
        try
        {
            product.SetPack(packName, packSize);
        }
        catch (GHOST.Domain.Exceptions.BusinessRuleValidationException exception)
        {
            return Result<ProductDto>.Failure(exception.Message);
        }
        _audit.Record(actorUserId, "Product.PackSet", "Product", product.Id.ToString(),
            System.Text.Json.JsonSerializer.Serialize(new { product.PackName, product.PackSize, product.Unit }));
        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return Result<ProductDto>.Success(ToDto(product));
    }

    public async Task<Result<ProductDto>> GetByBarcodeAsync(
        string barcode,
        CancellationToken cancellationToken = default)
    {
        var product = await _products.GetByBarcodeAsync(barcode.Trim(), cancellationToken);
        return product is null
            ? Result<ProductDto>.Failure("Product was not found.")
            : Result<ProductDto>.Success(ToDto(product));
    }

    public async Task<IReadOnlyList<StockMovementDto>> GetMovementsAsync(
        Guid productId,
        int take,
        CancellationToken cancellationToken = default)
    {
        var movements = await _products.GetMovementsAsync(productId, take, cancellationToken);
        var ids = movements.Where(m => m.Type == StockMovementType.Purchase).Select(m => m.Id).ToArray();
        var corrected = await _products.GetCorrectedQuantitiesAsync(ids, cancellationToken);
        return movements.Select(m => ToDto(m) with { CorrectedQuantity = corrected.GetValueOrDefault(m.Id) }).ToList();
    }

    public static ProductDto ToDto(Product p) => new(
        p.Id, p.Name, p.Barcode, p.Sku, p.Category, p.Unit, p.SalePrice, p.AvgCost,
        p.StockQuantity, p.MinStock, p.WarningStock, p.Status.ToString(), p.StockLevel.ToString(),
        p.TrackStock, p.StaffPrice, p.CreatedById, p.CreatedAt, p.IsIngredient, p.PrepSteps, p.PackName, p.PackSize);

    private static StockMovementDto ToDto(StockMovement m) => new(
        m.Id, m.Type.ToString(), m.QtyDelta, m.UnitCost, m.BalanceAfter, m.ShiftId, m.UserId,
        m.Reason, m.CreatedAt);
}
