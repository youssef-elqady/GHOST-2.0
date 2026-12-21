using GHOST.Domain.Common;
using GHOST.Domain.Enums;
using GHOST.Domain.Exceptions;

namespace GHOST.Domain.Entities;

/// <summary>
/// Sellable catalog item (SRS 4.4, ERD 6.4). Stock quantity and weighted average cost are
/// transactional balances that can only move through <see cref="ApplyMovement"/>, which
/// also produces the append-only <see cref="StockMovement"/> that explains the change.
/// </summary>
public sealed class Product : BaseEntity
{
    public const decimal DefaultMinStock = 10m;
    public const decimal DefaultWarningStock = 30m;

    private readonly List<StockMovement> _movements = new();
    private readonly List<ProductPriceHistory> _priceHistory = new();

    public string Name { get; private set; } = string.Empty;

    public string? Barcode { get; private set; }

    public string? Sku { get; private set; }

    public string Category { get; private set; } = string.Empty;

    public string Unit { get; private set; } = string.Empty;

    /// <summary>Whole EGP only (BD-13). Zero while the product is PendingPricing.</summary>
    public decimal SalePrice { get; private set; }

    public decimal AvgCost { get; private set; }

    /// <summary>The price this product is charged to staff at when they take it; null means the normal sale price.</summary>
    public decimal? StaffPrice { get; private set; }

    /// <summary>Special price for acquaintances and venue friends. Null means the product is not on the special list. Set by the admin only.</summary>
    public decimal? SpecialPrice { get; private set; }

    /// <summary>How this drink is made, in the owner's words. Shown to staff on the product card; a drink with no
    /// text of its own falls back to its category's text.</summary>
    public const int MaxPrepStepsLength = 4000;

    public string? PrepSteps { get; private set; }

    /// <summary>
    /// How this item arrives from the supplier (owner, 3 Dec 2026): a carton of milk is 1000 ml, a bag of sugar 1000 g.
    /// Stock, recipes and cost stay in the base unit; the pack is only how the person counts what was delivered.
    /// </summary>
    public const int MaxPackNameLength = 30;

    public string? PackName { get; private set; }

    /// <summary>The base units in one pack (1000 for a litre carton of milk measured in ml). Null means the item is not packed.</summary>
    public decimal? PackSize { get; private set; }

    public void SetPack(string? name, decimal? size)
    {
        var text = string.IsNullOrWhiteSpace(name) ? null : name.Trim();
        if (text is { Length: > MaxPackNameLength })
            throw new BusinessRuleValidationException($"The pack name cannot exceed {MaxPackNameLength} characters.");
        if (size is { } value && (value <= 0 || decimal.Round(value, 3) != value))
            throw new BusinessRuleValidationException("The pack size must be above zero with at most three decimals.");
        // A name without a size (or the reverse) would leave the intake screen guessing, so both go together.
        if (text is null || size is null) { PackName = null; PackSize = null; MarkAsUpdated(); return; }
        PackName = text;
        PackSize = size;
        MarkAsUpdated();
    }

    public void SetPrepSteps(string? steps)
    {
        var text = string.IsNullOrWhiteSpace(steps) ? null : steps.Trim();
        if (text is { Length: > MaxPrepStepsLength })
            throw new BusinessRuleValidationException($"The preparation steps cannot exceed {MaxPrepStepsLength} characters.");
        PrepSteps = text;
        MarkAsUpdated();
    }

    public void SetSpecialPrice(decimal? price)
    {
        if (price is { } p && (p < 0 || decimal.Round(p, 2) != p))
            throw new BusinessRuleValidationException("The special price must be zero or more with at most two decimal places.");
        SpecialPrice = price;
        MarkAsUpdated();
    }

    public decimal StockQuantity { get; private set; }

    /// <summary>Below this the stock is critical (SRS default: less than 10).</summary>
    public decimal MinStock { get; private set; }

    /// <summary>Below this the stock is low (SRS default: 10 to 30).</summary>
    public decimal WarningStock { get; private set; }

    public bool TrackStock { get; private set; }

    public ProductStatus Status { get; private set; }

    /// <summary>Whether this drink's recipe deducts stock on a real sale (owner, 6 Dec 2026): Draft deducts nothing until it is weighed, tasted and approved in the venue.</summary>
    public GHOST.Domain.Enums.RecipeStatus RecipeStatus { get; private set; }

    public Guid? RecipeApprovedById { get; private set; }

    public DateTimeOffset? RecipeApprovedAtUtc { get; private set; }

    public Guid? CreatedById { get; private set; }

    /// <summary>A raw material or packaging item used in recipes. Never sold directly; its stock may go below zero (sell and flag).</summary>
    public bool IsIngredient { get; private set; }

    /// <summary>How this ingredient is measured. Null on a sellable product and on ingredients created before the rule.</summary>
    public GHOST.Domain.Enums.IngredientUnitKind? UnitKind { get; private set; }

    /// <summary>The base unit a kind is kept in: grams, millilitres or pieces.</summary>
    public static string BaseUnitLabel(GHOST.Domain.Enums.IngredientUnitKind kind) => kind switch
    {
        GHOST.Domain.Enums.IngredientUnitKind.Weight => "جم",
        GHOST.Domain.Enums.IngredientUnitKind.Volume => "مل",
        _ => "قطعة"
    };

    public IReadOnlyCollection<StockMovement> Movements => _movements.AsReadOnly();

    public IReadOnlyCollection<ProductPriceHistory> PriceHistory => _priceHistory.AsReadOnly();

    private Product()
    {
    }

    /// <summary>Admin creates a sellable product with its price.</summary>
    public static Product CreateActive(
        string name,
        string? barcode,
        string? sku,
        string category,
        string unit,
        decimal salePrice,
        Guid createdById,
        decimal? minStock = null,
        decimal? warningStock = null,
        bool trackStock = true)
    {
        ValidateSalePrice(salePrice);
        var product = Build(name, barcode, sku, category, unit, createdById, minStock, warningStock, trackStock);
        product.SalePrice = salePrice;
        product.Status = ProductStatus.Active;
        return product;
    }

    /// <summary>Staff quick-add (FR-31, FR-36): no price, cannot be sold until an Admin prices it.</summary>
    public static Product CreatePendingPricing(
        string name,
        string? barcode,
        string category,
        string unit,
        Guid createdById,
        bool trackStock = true)
    {
        var product = Build(name, barcode, null, category, unit, createdById, null, null, trackStock);
        product.SalePrice = 0m;
        product.Status = ProductStatus.PendingPricing;
        return product;
    }

    /// <summary>An ingredient (milk, cup, straw...). Tracked in its own unit, priced by purchases, never sold on its own.</summary>
    public static Product CreateIngredient(string name, string unit, Guid createdById, GHOST.Domain.Enums.IngredientUnitKind? unitKind = null)
    {
        var product = Build(name, null, null, "خامات", unitKind is { } kind ? BaseUnitLabel(kind) : unit, createdById, null, null, true);
        product.SalePrice = 0m;
        product.Status = ProductStatus.PendingPricing;
        product.IsIngredient = true;
        product.UnitKind = unitKind;
        return product;
    }

    /// <summary>
    /// Defines how an ingredient is measured: its kind (weight, volume, piece) and, when it arrives in one, its pack
    /// (a carton of one litre, a pack of 250 g, a jar of 500 g). The base unit follows the kind, so the stock, the cost and
    /// every recipe line are in grams, millilitres or pieces and never in two units at once.
    /// </summary>
    public void DefineIngredientUnit(GHOST.Domain.Enums.IngredientUnitKind kind, string? packName, decimal? packSize)
    {
        if (!IsIngredient)
            throw new BusinessRuleValidationException("Only an ingredient is measured this way; a sellable product is sold by its own unit.");
        if (!Enum.IsDefined(kind))
            throw new BusinessRuleValidationException("The ingredient's unit kind is not valid.");
        SetPack(packName, packSize);
        UnitKind = kind;
        Unit = BaseUnitLabel(kind);
        MarkAsUpdated();
    }

    public void Rename(string name)
    {
        Name = RequiredText(name, "Name", 150);
        MarkAsUpdated();
    }

    /// <summary>Moves this product to another category (the category is plain text on the product).</summary>
    public void MoveToCategory(string category)
    {
        Category = RequiredText(category, "Category", 100);
        MarkAsUpdated();
    }

    /// <summary>
    /// Takes an ingredient out of stock because a drink that uses it was sold. The owner chose "sell and flag": the balance may
    /// go below zero so the admin sees which ingredient to restock. Cost leaves at the current average. The one thing it refuses
    /// is a row that does not track stock: there is no balance there to draw from, and the write used to fail at the database
    /// with the drink left unsellable.
    /// </summary>
    public StockMovement ConsumeForRecipe(decimal quantity, Guid userId, string reason, Guid? shiftId, string sourceType, Guid sourceId)
    {
        // A product that is also sold on its own (a can of soda poured into a drink) keeps one stock row:
        // it may be used by a recipe exactly like a plain ingredient.
        if (!IsIngredient && !IsSellable)
            throw new BusinessRuleValidationException("Only an ingredient or a sellable product can be used by a recipe.");
        // The row a recipe draws from has to be a balance the shop keeps. Deducting from a row the screens call untracked
        // wrote a negative balance the stock constraint refuses, so the sale failed with a bare database error and the
        // cashier could not sell the drink at all (defect register DEF-5). Refused here, once, for every caller: the sale,
        // a staff take, and anything added later. A made drink never reaches this line: a recipe is expanded to its
        // ingredients before anything is deducted.
        if (!TrackStock)
            throw new BusinessRuleValidationException(
                $"'{Name}' does not track stock, so a recipe cannot draw from it. Turn stock tracking on for it, then retry.");
        if (quantity <= 0 || decimal.Round(quantity, 3) != quantity)
            throw new BusinessRuleValidationException(
                "Quantity must be greater than zero with at most three decimal places.");

        var newQuantity = StockQuantity - quantity;
        var movement = StockMovement.Create(
            Id, StockMovementType.RecipeConsumption, -quantity, AvgCost, newQuantity, shiftId, userId, sourceType, sourceId, reason);
        StockQuantity = newQuantity;
        _movements.Add(movement);
        MarkAsUpdated();
        return movement;
    }

    public bool IsSellable => Status == ProductStatus.Active;

    public StockLevel StockLevel =>
        !TrackStock ? StockLevel.Untracked
        : StockQuantity < MinStock ? StockLevel.Critical
        : StockQuantity <= WarningStock ? StockLevel.Low
        : StockLevel.Good;

    /// <summary>Admin sets or changes the sale price and approves a pending product.</summary>
    public void SetSalePrice(decimal newPrice, Guid changedById, string? reason)
    {
        ValidateSalePrice(newPrice);

        if (Status == ProductStatus.Disabled)
            throw new BusinessRuleValidationException("A disabled product cannot be priced.");

        if (newPrice != SalePrice)
        {
            _priceHistory.Add(ProductPriceHistory.Create(
                Id, ProductPriceType.Sale, SalePrice, newPrice, changedById, reason));
            SalePrice = newPrice;
        }

        Status = ProductStatus.Active;
        MarkAsUpdated();
    }

    public void Disable()
    {
        Status = ProductStatus.Disabled;
        MarkAsUpdated();
    }

    public void Enable()
    {
        if (SalePrice <= 0)
            throw new BusinessRuleValidationException("Set a sale price before enabling this product.");

        Status = ProductStatus.Active;
        MarkAsUpdated();
    }

    public void SetStockThresholds(decimal minStock, decimal warningStock)
    {
        ValidateThresholds(minStock, warningStock);
        MinStock = minStock;
        WarningStock = warningStock;
        MarkAsUpdated();
    }

    /// <summary>
    /// Starts or stops counting this item's own stock row (owner, 6 Dec 2026: each ready product - a can, a bottle -
    /// deducts one unit per sale). An ingredient always tracks: every recipe draws from it. A made drink must never get
    /// here with tracking on - the handler refuses it first - because its ingredients are what leave the shelf, not a
    /// row of its own.
    /// </summary>
    /// <summary>Starts counting this item's own stock row. Nothing to refuse: a row of its own never hides a movement.</summary>
    public void StartTracking() => SetTracking(true);

    /// <summary>
    /// Stops counting this item's own stock row. The rule that refuses it lives here, in the entity, so no caller can
    /// switch tracking off behind the sale that keeps deducting from it (owner, 7 Dec 2026). The caller states what the
    /// drinks say about this product, because the domain does not read recipe tables: a caller that has not looked cannot
    /// pass the answer by accident, and the argument has no default.
    ///
    /// A product a recipe pours must track: ConsumeForRecipe refuses an untracked row, the low-stock card reads tracked
    /// products only, and a reversed staff take restores tracked components only. Switching it off would leave every
    /// drink that pours it unable to sell.
    /// </summary>
    public void StopTracking(bool pouredByAnApprovedRecipe)
    {
        if (IsIngredient)
            throw new BusinessRuleValidationException("An ingredient always tracks stock: the recipes draw from it.");
        if (pouredByAnApprovedRecipe)
            throw new BusinessRuleValidationException("This product is used in a drink's recipe, so a sale keeps deducting from it. Remove it from the recipes first if you want to stop tracking it.");
        SetTracking(false);
    }

    private void SetTracking(bool track)
    {
        TrackStock = track;
        MarkAsUpdated();
    }

    /// <summary>
    /// A recipe that exists but is not yet approved in the venue (owner, 6 Dec 2026). Any edit to the lines returns an
    /// approved recipe here too: what was weighed no longer matches the lines, so it waits for a fresh approval.
    /// </summary>
    public void MarkRecipeDraft()
    {
        RecipeStatus = GHOST.Domain.Enums.RecipeStatus.Draft;
        RecipeApprovedById = null;
        RecipeApprovedAtUtc = null;
        MarkAsUpdated();
    }

    /// <summary>The last line left the recipe: there is nothing to approve and nothing to deduct.</summary>
    public void MarkRecipeCleared()
    {
        RecipeStatus = GHOST.Domain.Enums.RecipeStatus.None;
        RecipeApprovedById = null;
        RecipeApprovedAtUtc = null;
        MarkAsUpdated();
    }

    /// <summary>Approves the draft after it was weighed and tasted in the venue: from this sale on, the recipe deducts.</summary>
    public void ApproveRecipe(Guid userId)
    {
        if (IsIngredient)
            throw new BusinessRuleValidationException("An ingredient has no recipe to approve.");
        if (RecipeStatus != GHOST.Domain.Enums.RecipeStatus.Draft)
            throw new BusinessRuleValidationException("Only a draft recipe can be approved.");
        RecipeStatus = GHOST.Domain.Enums.RecipeStatus.Approved;
        RecipeApprovedById = userId;
        RecipeApprovedAtUtc = GhostClock.UtcNow;
        MarkAsUpdated();
    }

    /// <summary>Sets the price staff are charged when they take this product. Null clears it back to the sale price.</summary>
    public void SetStaffPrice(decimal? staffPrice, Guid userId)
    {
        if (staffPrice is { } price)
        {
            if (price < 0)
                throw new BusinessRuleValidationException("A staff price cannot be negative.");
            StaffPrice = decimal.Round(price, 2, MidpointRounding.AwayFromZero);
        }
        else
        {
            StaffPrice = null;
        }

        MarkAsUpdated();
    }

    /// <summary>
    /// Dry run of <see cref="ApplyMovement"/>: throws the refusal ApplyMovement would throw and changes nothing. Used by callers that
    /// move several products or cash too, so every refusal happens before the first change.
    /// </summary>
    public void EnsureCanApplyMovement(StockMovementType type, decimal quantity, decimal? unitCost = null)
    {
        if (!TrackStock)
            throw new BusinessRuleValidationException("This product does not track stock.");

        if (quantity <= 0 || decimal.Round(quantity, 3) != quantity)
            throw new BusinessRuleValidationException(
                "Quantity must be greater than zero with at most three decimal places.");

        if (type == StockMovementType.Sale && !IsSellable)
            throw new BusinessRuleValidationException(
                Status == ProductStatus.PendingPricing
                    ? "This product is waiting for an Admin to set its price and cannot be sold yet."
                    : "A disabled product cannot be sold.");

        var newQuantity = StockQuantity + (IsInbound(type) ? quantity : -quantity);
        if (newQuantity < 0)
            throw new BusinessRuleValidationException(
                $"Insufficient stock. Available: {StockQuantity:N3}; requested: {quantity:N3}.");

        if (type == StockMovementType.Purchase && (unitCost is null || unitCost < 0))
            throw new BusinessRuleValidationException("A purchase needs a unit cost of zero or more.");
    }

    /// <summary>
    /// The only way stock changes. Purchases at a known cost update the weighted average cost.
    /// Stock never goes below zero (constraint 9) and cost-less outflows use the current
    /// average cost. A reason is mandatory.
    /// </summary>
    public StockMovement ApplyMovement(
        StockMovementType type,
        decimal quantity,
        Guid userId,
        string? reason,
        Guid? shiftId = null,
        decimal? unitCost = null,
        string? sourceType = null,
        Guid? sourceId = null)
    {
        EnsureCanApplyMovement(type, quantity, unitCost);

        var direction = IsInbound(type) ? 1 : -1;
        var delta = direction * quantity;
        var newQuantity = StockQuantity + delta;

        decimal cost;
        if (type == StockMovementType.Purchase)
        {
            if (unitCost is null || unitCost < 0)
                throw new BusinessRuleValidationException("A purchase needs a unit cost of zero or more.");

            cost = unitCost.Value;
            var totalCost = (StockQuantity * AvgCost) + (quantity * cost);
            var oldAvg = AvgCost;
            AvgCost = decimal.Round(totalCost / newQuantity, 4, MidpointRounding.AwayFromZero);

            if (AvgCost != oldAvg)
                _priceHistory.Add(ProductPriceHistory.Create(
                    Id, ProductPriceType.Cost, oldAvg, AvgCost, userId, "Purchase"));
        }
        else if (type == StockMovementType.PurchaseReversal && unitCost is >= 0 && newQuantity > 0)
        {
            // Undo the purchase's effect on the average cost: the goods and their cost leave together.
            cost = unitCost.Value;
            var remainingValue = (StockQuantity * AvgCost) - (quantity * cost);
            var oldAvg = AvgCost;
            // Only when the result is a valid positive average. Otherwise (some of it was already sold, the numbers no longer
            // add up) the average is left alone rather than corrupted.
            if (remainingValue > 0)
            {
                AvgCost = decimal.Round(remainingValue / newQuantity, 4, MidpointRounding.AwayFromZero);
                if (AvgCost != oldAvg)
                    _priceHistory.Add(ProductPriceHistory.Create(
                        Id, ProductPriceType.Cost, oldAvg, AvgCost, userId, "PurchaseReversal"));
            }
        }
        else
        {
            cost = unitCost ?? AvgCost;
        }

        var movement = StockMovement.Create(
            Id, type, delta, cost, newQuantity, shiftId, userId, sourceType, sourceId, reason);

        StockQuantity = newQuantity;
        _movements.Add(movement);
        MarkAsUpdated();
        return movement;
    }

    /// <summary>Gives a product its barcode once; a barcode is never silently replaced.</summary>
    public void AssignBarcode(string barcode)
    {
        if (!string.IsNullOrEmpty(Barcode))
            throw new BusinessRuleValidationException("This product already has a barcode.");

        Barcode = OptionalCode(barcode, "Barcode", 64)
            ?? throw new BusinessRuleValidationException("Barcode is required.");
        MarkAsUpdated();
    }

    /// <summary>
    /// Applies an approved stocktake difference (counted minus the system quantity at count time).
    /// The delta is signed, so surpluses add stock and shortages remove it. Never goes below zero.
    /// </summary>
    public StockMovement ApplyStocktakeAdjustment(
        decimal delta,
        Guid userId,
        string? reason,
        Guid sourceId)
    {
        if (!TrackStock)
            throw new BusinessRuleValidationException("This product does not track stock.");

        if (delta == 0 || decimal.Round(delta, 3) != delta)
            throw new BusinessRuleValidationException("The stocktake difference must be non-zero with at most three decimals.");

        var newQuantity = StockQuantity + delta;
        if (newQuantity < 0)
            throw new BusinessRuleValidationException(
                $"'{Name}': the adjustment would take stock below zero (current {StockQuantity:N3}, difference {delta:N3}).");

        var movement = StockMovement.Create(
            Id, StockMovementType.StocktakeAdjustment, delta, AvgCost, newQuantity, null, userId,
            nameof(Stocktake), sourceId, reason);

        StockQuantity = newQuantity;
        _movements.Add(movement);
        MarkAsUpdated();
        return movement;
    }

    public static bool IsInbound(StockMovementType type) => type is
        StockMovementType.Purchase or
        StockMovementType.SaleReturn or
        StockMovementType.StaffConsumptionReversal;

    private static Product Build(
        string name,
        string? barcode,
        string? sku,
        string category,
        string unit,
        Guid createdById,
        decimal? minStock,
        decimal? warningStock,
        bool trackStock)
    {
        if (createdById == Guid.Empty)
            throw new BusinessRuleValidationException("The acting user is required.");

        var min = minStock ?? DefaultMinStock;
        var warning = warningStock ?? DefaultWarningStock;
        ValidateThresholds(min, warning);

        return new Product
        {
            Name = RequiredText(name, "Name", 150),
            Barcode = OptionalCode(barcode, "Barcode", 64),
            Sku = OptionalCode(sku, "SKU", 64),
            Category = RequiredText(category, "Category", 100),
            Unit = RequiredText(unit, "Unit", 30),
            MinStock = min,
            WarningStock = warning,
            TrackStock = trackStock,
            CreatedById = createdById
        };
    }

    private static void ValidateSalePrice(decimal price)
    {
        if (price <= 0)
            throw new BusinessRuleValidationException("Sale price must be greater than zero.");

        if (decimal.Floor(price) != price)
            throw new BusinessRuleValidationException("Sale price must be a whole number of EGP (BD-13).");
    }

    private static void ValidateThresholds(decimal min, decimal warning)
    {
        if (min < 0 || warning < min)
            throw new BusinessRuleValidationException(
                "Stock thresholds must satisfy 0 <= critical <= warning.");
    }

    private static string RequiredText(string? value, string field, int max)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new BusinessRuleValidationException($"{field} is required.");

        var trimmed = value.Trim();
        if (trimmed.Length > max)
            throw new BusinessRuleValidationException($"{field} cannot exceed {max} characters.");

        return trimmed;
    }

    private static string? OptionalCode(string? value, string field, int max)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;

        var trimmed = value.Trim();
        if (trimmed.Length > max)
            throw new BusinessRuleValidationException($"{field} cannot exceed {max} characters.");

        return trimmed;
    }
}

public enum StockLevel
{
    Untracked = 0,
    Critical = 1,
    Low = 2,
    Good = 3
}
