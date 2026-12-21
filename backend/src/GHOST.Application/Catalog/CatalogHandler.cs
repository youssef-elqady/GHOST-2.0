using System.Text.Json;
using GHOST.Application.Abstractions.Auditing;
using GHOST.Application.Abstractions.Persistence;
using GHOST.Application.Common.Exceptions;
using GHOST.Application.Common.Result;
using GHOST.Domain.Entities;
using GHOST.Domain.Exceptions;

namespace GHOST.Application.Catalog;

public sealed record CategoryDto(Guid Id, string Name, string IconKey, int SortOrder, bool IsHidden, string? BuiltInKey, string? PrepSteps = null);
/// <summary>One line of a drink's recipe as the barista needs it: what and how much. No cost, by design.</summary>
public sealed record ProductCardIngredientDto(string Name, string Unit, decimal Quantity);
/// <summary>What the staff card shows for a product: how it is made and what goes in it. Prices and costs are never here.</summary>
public sealed record ProductCardDto(Guid ProductId, string Name, string Category, string? PrepSteps, IReadOnlyList<ProductCardIngredientDto> Ingredients);
public sealed record RecipeLineDto(Guid IngredientId, string IngredientName, string Unit, decimal Quantity, decimal UnitCost, decimal LineCost);
/// <summary>
/// A drink's recipe with its state (owner, 6 Dec 2026): None means no lines, Draft is loaded but deducts nothing until
/// the venue approves it, Approved deducts on a real sale.
/// </summary>
public sealed record RecipeDto(Guid ProductId, IReadOnlyList<RecipeLineDto> Lines, decimal TotalCost, string RecipeStatus, DateTimeOffset? RecipeApprovedAtUtc);
/// <summary>One drink with its recipe cost, for the Admin's cost list. Same math as the cost frozen on a sale.</summary>
public sealed record DrinkCostDto(Guid ProductId, string Name, decimal SalePrice, IReadOnlyList<RecipeLineDto> Lines, decimal TotalCost);

/// <summary>Storage for POS categories (tiles) and recipe lines.</summary>
public interface ICatalogStore
{
    Task<IReadOnlyList<ProductCategory>> ListCategoriesAsync(CancellationToken cancellationToken = default);
    Task<ProductCategory?> GetCategoryAsync(Guid id, CancellationToken cancellationToken = default);
    Task<ProductCategory?> FindCategoryByNormalizedNameAsync(string normalizedName, CancellationToken cancellationToken = default);
    Task AddCategoryAsync(ProductCategory category, CancellationToken cancellationToken = default);
    void RemoveCategory(ProductCategory category);
    /// <summary>Products (tracked) whose category text equals this name, ignoring spacing and Arabic letter variants.</summary>
    Task<IReadOnlyList<Product>> ProductsInCategoryAsync(string name, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<RecipeLine>> GetRecipeAsync(Guid productId, CancellationToken cancellationToken = default);
    /// <summary>Active and inactive lines, so a re-added ingredient reactivates its old row instead of duplicating it.</summary>
    Task<IReadOnlyList<RecipeLine>> GetRecipeIncludingInactiveAsync(Guid productId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<RecipeLine>> GetRecipesAsync(IReadOnlyCollection<Guid> productIds, CancellationToken cancellationToken = default);
    /// <summary>Only lines whose drink's recipe the venue approved: what a real sale reads to deduct stock.</summary>
    Task<IReadOnlyList<RecipeLine>> GetApprovedRecipesAsync(IReadOnlyCollection<Guid> productIds, CancellationToken cancellationToken = default);
    Task AddRecipeLineAsync(RecipeLine line, CancellationToken cancellationToken = default);
    void RemoveRecipeLine(RecipeLine line);
}

/// <summary>
/// Admin tools for the POS tiles and for recipes. A drink's recipe lists ingredients with the quantity of one serving, in the
/// ingredient's own unit. Recipes are what the sale reads to take ingredients out of stock.
/// </summary>
public sealed class CatalogHandler
{
    public const int MaxRecipeLines = 40;

    private readonly ICatalogStore _store;
    private readonly IProductRepository _products;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IAuditTrail _audit;

    public CatalogHandler(ICatalogStore store, IProductRepository products, IUnitOfWork unitOfWork, IAuditTrail audit)
    {
        _store = store;
        _products = products;
        _unitOfWork = unitOfWork;
        _audit = audit;
    }

    private static CategoryDto ToDto(ProductCategory c) => new(c.Id, c.Name, c.IconKey, c.SortOrder, c.IsHidden, c.BuiltInKey, c.PrepSteps);

    public async Task<IReadOnlyList<CategoryDto>> ListCategoriesAsync(CancellationToken cancellationToken = default)
        => (await _store.ListCategoriesAsync(cancellationToken)).Select(ToDto).ToList();

    public async Task<Result<CategoryDto>> CreateCategoryAsync(string? name, string? iconKey, Guid actorUserId, CancellationToken cancellationToken = default)
    {
        try
        {
            var all = await _store.ListCategoriesAsync(cancellationToken);
            var category = ProductCategory.Create(name, iconKey, (all.Count == 0 ? 0 : all.Max(c => c.SortOrder)) + 1);
            if (await _store.FindCategoryByNormalizedNameAsync(category.NormalizedName, cancellationToken) is not null)
                return Result<CategoryDto>.Failure("A category with this name already exists.");
            await _store.AddCategoryAsync(category, cancellationToken);
            _audit.Record(actorUserId, "Category.Created", "Category", category.Id.ToString(), JsonSerializer.Serialize(new { category.Name, category.IconKey }));
            await _unitOfWork.SaveChangesAsync(cancellationToken);
            return Result<CategoryDto>.Success(ToDto(category));
        }
        catch (BusinessRuleValidationException ex) { return Result<CategoryDto>.Failure(ex.Message); }
        catch (PersistenceConflictException) { return Result<CategoryDto>.Failure("A category with this name already exists."); }
    }

    /// <summary>Renames, changes the icon, hides or shows a category. A rename also moves the products that carried the old name.</summary>
    public async Task<Result<CategoryDto>> UpdateCategoryAsync(Guid id, string? name, string? iconKey, bool? isHidden, Guid actorUserId, CancellationToken cancellationToken = default)
    {
        var category = await _store.GetCategoryAsync(id, cancellationToken);
        if (category is null)
            return Result<CategoryDto>.Failure("The category was not found.");
        try
        {
            var oldName = category.Name;
            if (name is not null && NameChanged(category, name))
            {
                var probe = ProductCategory.Create(name, null, 0);
                var clash = await _store.FindCategoryByNormalizedNameAsync(probe.NormalizedName, cancellationToken);
                if (clash is not null && clash.Id != category.Id)
                    return Result<CategoryDto>.Failure("A category with this name already exists.");
                var carried = await _store.ProductsInCategoryAsync(oldName, cancellationToken);
                category.Rename(name);
                foreach (var product in carried) product.MoveToCategory(category.Name);
            }
            if (iconKey is not null) category.SetIcon(iconKey);
            if (isHidden is { } hidden) category.SetHidden(hidden);
            _audit.Record(actorUserId, "Category.Updated", "Category", category.Id.ToString(),
                JsonSerializer.Serialize(new { from = oldName, to = category.Name, category.IconKey, category.IsHidden }));
            await _unitOfWork.SaveChangesAsync(cancellationToken);
            return Result<CategoryDto>.Success(ToDto(category));
        }
        catch (BusinessRuleValidationException ex) { return Result<CategoryDto>.Failure(ex.Message); }
        catch (PersistenceConflictException) { return Result<CategoryDto>.Failure("A category with this name already exists."); }
    }

    private static bool NameChanged(ProductCategory category, string name)
        => GHOST.Domain.Common.NameNormalizer.Fold(name) != category.NormalizedName || GHOST.Domain.Common.NameNormalizer.Display(name) != category.Name;

    /// <summary>Moves every product of one category into another, then the first can be deleted.</summary>
    public async Task<Result<int>> MoveProductsAsync(Guid fromId, Guid toId, Guid actorUserId, CancellationToken cancellationToken = default)
    {
        if (fromId == toId)
            return Result<int>.Failure("Choose a different category to move the products to.");
        var from = await _store.GetCategoryAsync(fromId, cancellationToken);
        var to = await _store.GetCategoryAsync(toId, cancellationToken);
        if (from is null || to is null)
            return Result<int>.Failure("The category was not found.");
        var moved = await _store.ProductsInCategoryAsync(from.Name, cancellationToken);
        foreach (var product in moved) product.MoveToCategory(to.Name);
        _audit.Record(actorUserId, "Category.ProductsMoved", "Category", from.Id.ToString(), JsonSerializer.Serialize(new { from = from.Name, to = to.Name, count = moved.Count }));
        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return Result<int>.Success(moved.Count);
    }

    /// <summary>Nothing is ever deleted: the category is hidden. A category that still has products is refused; move them first.</summary>
    public async Task<Result<bool>> DeleteCategoryAsync(Guid id, Guid actorUserId, CancellationToken cancellationToken = default)
    {
        var category = await _store.GetCategoryAsync(id, cancellationToken);
        if (category is null)
            return Result<bool>.Failure("The category was not found.");
        if (category.IsHidden)
            return Result<bool>.Failure("This category is already hidden.");
        if ((await _store.ProductsInCategoryAsync(category.Name, cancellationToken)).Count > 0)
            return Result<bool>.Failure("This category still has products. Move them to another category first.");
        category.SetHidden(true);
        _audit.Record(actorUserId, "Category.Hidden", "Category", category.Id.ToString(), JsonSerializer.Serialize(new { category.Name }));
        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return Result<bool>.Success(true);
    }

    public async Task<Result<ProductDto2>> CreateIngredientAsync(string? name, string? unit, Guid actorUserId, CancellationToken cancellationToken = default, GHOST.Domain.Enums.IngredientUnitKind? unitKind = null)
    {
        try
        {
            // An ingredient and a product share one namespace: a name the venue already has is the same item, and a second
            // row would split its stock (DEF-1, 20 Dec 2026).
            var duplicateName = await _products.ExistingNameErrorAsync(name, null, cancellationToken);
            if (duplicateName is not null)
                return Result<ProductDto2>.Failure(duplicateName);

            var ingredient = Product.CreateIngredient(name ?? string.Empty, unit ?? string.Empty, actorUserId, unitKind);
            await _products.AddAsync(ingredient, cancellationToken);
            _audit.Record(actorUserId, "Ingredient.Created", "Product", ingredient.Id.ToString(), JsonSerializer.Serialize(new { ingredient.Name, ingredient.Unit, unitKind = ingredient.UnitKind?.ToString() }));
            await _unitOfWork.SaveChangesAsync(cancellationToken);
            return Result<ProductDto2>.Success(new ProductDto2(ingredient.Id, ingredient.Name, ingredient.Unit));
        }
        catch (BusinessRuleValidationException ex) { return Result<ProductDto2>.Failure(ex.Message); }
    }

    /// <summary>
    /// The staff card: the preparation steps of the product's category and the ingredients of one serving, in the
    /// ingredient's own unit. Deliberately carries no cost and no price, so a Staff token can read it.
    /// </summary>
    public async Task<Result<ProductCardDto>> GetProductCardAsync(Guid productId, CancellationToken cancellationToken = default)
    {
        var product = await _products.GetAsync(productId, cancellationToken);
        if (product is null)
            return Result<ProductCardDto>.Failure("The product was not found.");

        // The drink's own steps win; a drink without its own text shows its category's text.
        string? prepSteps = product.PrepSteps;
        var normalized = GHOST.Domain.Common.NameNormalizer.Fold(product.Category ?? string.Empty);
        if (prepSteps is null && normalized.Length > 0)
            prepSteps = (await _store.FindCategoryByNormalizedNameAsync(normalized, cancellationToken))?.PrepSteps;

        var lines = await _store.GetRecipeAsync(productId, cancellationToken);
        var ingredients = (await _products.GetManyAsync(lines.Select(l => l.IngredientId).ToList(), cancellationToken)).ToDictionary(p => p.Id);
        var items = lines
            .Where(l => ingredients.ContainsKey(l.IngredientId))
            .Select(l => new ProductCardIngredientDto(ingredients[l.IngredientId].Name, ingredients[l.IngredientId].Unit, l.Quantity))
            .OrderBy(i => i.Name)
            .ToList();

        return Result<ProductCardDto>.Success(new ProductCardDto(product.Id, product.Name, product.Category ?? string.Empty, prepSteps, items));
    }

    /// <summary>The Admin writes how a family of drinks is made. Staff read it through the product card.</summary>
    public async Task<Result<CategoryDto>> SetCategoryPrepStepsAsync(Guid id, string? steps, Guid actorUserId, CancellationToken cancellationToken = default)
    {
        var category = await _store.GetCategoryAsync(id, cancellationToken);
        if (category is null)
            return Result<CategoryDto>.Failure("The category was not found.");
        try
        {
            category.SetPrepSteps(steps);
            _audit.Record(actorUserId, "Category.PrepStepsSet", "Category", category.Id.ToString(),
                JsonSerializer.Serialize(new { category.Name, length = category.PrepSteps?.Length ?? 0 }));
            await _unitOfWork.SaveChangesAsync(cancellationToken);
            return Result<CategoryDto>.Success(ToDto(category));
        }
        catch (BusinessRuleValidationException ex) { return Result<CategoryDto>.Failure(ex.Message); }
    }

    public async Task<Result<RecipeDto>> GetRecipeAsync(Guid productId, CancellationToken cancellationToken = default)
    {
        var product = await _products.GetAsync(productId, cancellationToken);
        if (product is null)
            return Result<RecipeDto>.Failure("The product was not found.");
        return Result<RecipeDto>.Success(await BuildRecipeAsync(product, cancellationToken));
    }

    /// <summary>
    /// Approves a draft recipe after it was weighed and tasted in the venue (owner, 6 Dec 2026): from the next sale the
    /// recipe deducts. Editing the lines later returns it to Draft, so a changed recipe never deducts unweighed.
    /// </summary>
    public async Task<Result<RecipeDto>> ApproveRecipeAsync(Guid productId, Guid actorUserId, CancellationToken cancellationToken = default)
    {
        var product = await _products.GetAsync(productId, cancellationToken);
        if (product is null)
            return Result<RecipeDto>.Failure("The product was not found.");
        if (product.IsIngredient)
            return Result<RecipeDto>.Failure("An ingredient has no recipe to approve.");
        var lines = await _store.GetRecipeAsync(productId, cancellationToken);
        if (lines.Count == 0)
            return Result<RecipeDto>.Failure("This drink has no recipe lines to approve.");
        // The same rule the line already carries, applied to every line: a component that does not track stock and has no
        // recipe of its own would leave the drink unsellable the moment the recipe starts deducting. Refused before the
        // recipe reaches the till, with the component named so the Admin can fix it (defect register DEF-5).
        var components = (await _products.GetManyAsync(lines.Select(l => l.IngredientId).Distinct().ToList(), cancellationToken)).ToDictionary(p => p.Id);
        foreach (var line in lines)
        {
            if (!components.TryGetValue(line.IngredientId, out var component))
                continue;
            var untracked = await UntrackedComponentProblemAsync(component, cancellationToken);
            if (untracked is not null)
                return Result<RecipeDto>.Failure(untracked);
        }
        if (product.RecipeStatus == GHOST.Domain.Enums.RecipeStatus.Approved)
            return Result<RecipeDto>.Success(await BuildRecipeAsync(product, cancellationToken));
        try
        {
            // A product whose lines predate the state column: the lines make it a draft, then it is approved.
            if (product.RecipeStatus == GHOST.Domain.Enums.RecipeStatus.None)
                product.MarkRecipeDraft();
            product.ApproveRecipe(actorUserId);
            _audit.Record(actorUserId, "Recipe.Approved", "Product", productId.ToString(), JsonSerializer.Serialize(new { lines = lines.Count }));
            await _unitOfWork.SaveChangesAsync(cancellationToken);
        }
        catch (BusinessRuleValidationException ex) { return Result<RecipeDto>.Failure(ex.Message); }
        catch (PersistenceConflictException) { return Result<RecipeDto>.Failure("The recipe changed meanwhile. Reload and try again."); }
        return Result<RecipeDto>.Success(await BuildRecipeAsync(product, cancellationToken));
    }

    /// <summary>Adds an ingredient to a drink, or changes its quantity when it is already there.</summary>
    public async Task<Result<RecipeDto>> SetRecipeLineAsync(Guid productId, Guid ingredientId, decimal quantity, Guid actorUserId, CancellationToken cancellationToken = default)
    {
        var drink = await _products.GetAsync(productId, cancellationToken);
        if (drink is null)
            return Result<RecipeDto>.Failure("The product was not found.");
        if (drink.IsIngredient)
            return Result<RecipeDto>.Failure("An ingredient cannot have a recipe.");
        var ingredient = await _products.GetAsync(ingredientId, cancellationToken);
        if (ingredientId == productId)
            return Result<RecipeDto>.Failure("A drink cannot be an ingredient of itself.");
        // A product that is sold on its own may also be poured into a drink, so it has one stock row.
        if (ingredient is null || (!ingredient.IsIngredient && !ingredient.IsSellable))
            return Result<RecipeDto>.Failure("The ingredient was not found.");
        // Checked here, at the line, and again at approval: a component whose own row a sale would deduct must track
        // stock, or the sale of the drink stops at the till with a database error (defect register DEF-5).
        var untracked = await UntrackedComponentProblemAsync(ingredient, cancellationToken);
        if (untracked is not null)
            return Result<RecipeDto>.Failure(untracked);
        try
        {
            var lines = await _store.GetRecipeAsync(productId, cancellationToken);
            var existing = lines.FirstOrDefault(l => l.IngredientId == ingredientId);
            if (existing is null)
            {
                var removed = (await _store.GetRecipeIncludingInactiveAsync(productId, cancellationToken)).FirstOrDefault(l => l.IngredientId == ingredientId);
                if (removed is not null)
                {
                    removed.Reactivate();
                    removed.SetQuantity(quantity);
                }
                else
                {
                    if (lines.Count >= MaxRecipeLines)
                        return Result<RecipeDto>.Failure("A recipe cannot have more than 40 ingredients.");
                    await _store.AddRecipeLineAsync(RecipeLine.Create(productId, ingredientId, quantity), cancellationToken);
                }
            }
            else existing.SetQuantity(quantity);
            // An edited recipe is a draft again: what the venue weighed is no longer these lines (owner, 6 Dec 2026).
            if (drink.RecipeStatus != GHOST.Domain.Enums.RecipeStatus.Draft)
            {
                var was = drink.RecipeStatus;
                drink.MarkRecipeDraft();
                _audit.Record(actorUserId, "Recipe.Drafted", "Product", productId.ToString(), JsonSerializer.Serialize(new { reason = "edited", was = was.ToString() }));
            }
            _audit.Record(actorUserId, "Recipe.LineSet", "Product", productId.ToString(), JsonSerializer.Serialize(new { ingredient = ingredient.Name, quantity }));
            await _unitOfWork.SaveChangesAsync(cancellationToken);
        }
        catch (BusinessRuleValidationException ex) { return Result<RecipeDto>.Failure(ex.Message); }
        catch (PersistenceConflictException) { return Result<RecipeDto>.Failure("The recipe changed meanwhile. Reload and try again."); }
        return Result<RecipeDto>.Success(await BuildRecipeAsync(drink, cancellationToken));
    }

    public async Task<Result<RecipeDto>> RemoveRecipeLineAsync(Guid productId, Guid ingredientId, Guid actorUserId, CancellationToken cancellationToken = default)
    {
        var lines = await _store.GetRecipeAsync(productId, cancellationToken);
        var line = lines.FirstOrDefault(l => l.IngredientId == ingredientId);
        if (line is null)
            return Result<RecipeDto>.Failure("The ingredient is not in this recipe.");
        var drink = await _products.GetAsync(productId, cancellationToken);
        if (drink is null)
            return Result<RecipeDto>.Failure("The product was not found.");
        line.Deactivate();
        // Removing a line changes what deducts: back to draft, or no recipe at all when it was the last line.
        if (lines.Count <= 1)
        {
            drink.MarkRecipeCleared();
            _audit.Record(actorUserId, "Recipe.Cleared", "Product", productId.ToString(), JsonSerializer.Serialize(new { reason = "last line removed" }));
        }
        else if (drink.RecipeStatus != GHOST.Domain.Enums.RecipeStatus.Draft)
        {
            var was = drink.RecipeStatus;
            drink.MarkRecipeDraft();
            _audit.Record(actorUserId, "Recipe.Drafted", "Product", productId.ToString(), JsonSerializer.Serialize(new { reason = "line removed", was = was.ToString() }));
        }
        _audit.Record(actorUserId, "Recipe.LineRemoved", "Product", productId.ToString(), JsonSerializer.Serialize(new { ingredientId }));
        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return Result<RecipeDto>.Success(await BuildRecipeAsync(drink, cancellationToken));
    }

    /// <summary>
    /// What is wrong with a component a recipe names, or null when it is fine. A component whose own stock row a sale
    /// deducts must track stock; a made drink with a recipe of its own never gets deducted (the sale walks it down to its
    /// materials), so it may stay untracked - that is the mixed cup that names two juices.
    /// </summary>
    private async Task<string?> UntrackedComponentProblemAsync(Product component, CancellationToken cancellationToken)
    {
        if (component.TrackStock)
            return null;
        var ownRecipe = await _store.GetRecipeIncludingInactiveAsync(component.Id, cancellationToken);
        if (ownRecipe.Count > 0)
            return null;
        return $"'{component.Name}' does not track stock, so a sale that pours it would stop at the till. Turn stock tracking on for it, or give it a recipe of its own.";
    }

    private async Task<RecipeDto> BuildRecipeAsync(Product product, CancellationToken cancellationToken)
    {
        var productId = product.Id;
        var lines = await _store.GetRecipeAsync(productId, cancellationToken);
        var ingredients = (await _products.GetManyAsync(lines.Select(l => l.IngredientId).ToList(), cancellationToken)).ToDictionary(p => p.Id);
        var dtos = lines.Where(l => ingredients.ContainsKey(l.IngredientId)).Select(l =>
        {
            var i = ingredients[l.IngredientId];
            return new RecipeLineDto(i.Id, i.Name, i.Unit, l.Quantity, i.AvgCost, decimal.Round(l.Quantity * i.AvgCost, 4, MidpointRounding.AwayFromZero));
        }).OrderBy(d => d.IngredientName).ToList();
        // Same rounding as the cost a sale freezes (sum of qty x average cost, rounded to 4 places), so the number the Admin reads here is the number profit uses.
        return new RecipeDto(productId, dtos, decimal.Round(lines.Where(l => ingredients.ContainsKey(l.IngredientId)).Sum(l => l.Quantity * ingredients[l.IngredientId].AvgCost), 4, MidpointRounding.AwayFromZero),
            product.RecipeStatus.ToString(), product.RecipeApprovedAtUtc);
    }

    /// <summary>Every drink that has a recipe, with its cost lines. Admin only.</summary>
    /// <summary>
    /// The ingredients module's own list: every ingredient with the unit it is measured in, its pack, its stock, what one
    /// base unit costs, and how many drinks use it. Not the products list with a flag on it (owner's ruling, 3 Dec 22:46).
    /// </summary>
    public async Task<IReadOnlyList<IngredientRowDto>> ListIngredientsAsync(CancellationToken cancellationToken = default)
    {
        var all = await _products.ListAsync(null, null, cancellationToken);
        var ingredients = all.Where(p => p.IsIngredient).OrderBy(p => p.Name, StringComparer.Ordinal).ToList();
        var drinks = all.Where(p => !p.IsIngredient).ToList();
        var recipes = drinks.Count == 0
            ? Array.Empty<RecipeLine>()
            : (IReadOnlyList<RecipeLine>)await _store.GetRecipesAsync(drinks.Select(d => d.Id).ToList(), cancellationToken);
        var usage = recipes.GroupBy(r => r.IngredientId).ToDictionary(g => g.Key, g => g.Count());
        return ingredients.Select(i => new IngredientRowDto(
            i.Id,
            i.Name,
            i.UnitKind?.ToString(),
            i.Unit,
            i.PackName,
            i.PackSize,
            i.StockQuantity,
            i.AvgCost,
            i.TrackStock,
            usage.TryGetValue(i.Id, out var count) ? count : 0)).ToList();
    }

    /// <summary>Where one ingredient is used: each drink that has it, how much per serving, and what that much costs.</summary>
    public async Task<Result<IReadOnlyList<IngredientUsageDto>>> GetIngredientUsageAsync(Guid ingredientId, CancellationToken cancellationToken = default)
    {
        var ingredient = await _products.GetAsync(ingredientId, cancellationToken);
        if (ingredient is null || !ingredient.IsIngredient)
            return Result<IReadOnlyList<IngredientUsageDto>>.Failure("Ingredient was not found.");

        var drinks = (await _products.ListAsync(null, null, cancellationToken)).Where(p => !p.IsIngredient).ToList();
        if (drinks.Count == 0)
            return Result<IReadOnlyList<IngredientUsageDto>>.Success(Array.Empty<IngredientUsageDto>());

        var recipes = await _store.GetRecipesAsync(drinks.Select(d => d.Id).ToList(), cancellationToken);
        var byDrink = recipes.Where(r => r.IngredientId == ingredientId).GroupBy(r => r.ProductId).ToDictionary(g => g.Key, g => g.Sum(x => x.Quantity));
        var rows = drinks.Where(d => byDrink.ContainsKey(d.Id))
            .Select(d => new IngredientUsageDto(
                d.Id,
                d.Name,
                byDrink[d.Id],
                ingredient.Unit,
                decimal.Round(byDrink[d.Id] * ingredient.AvgCost, 4, MidpointRounding.AwayFromZero)))
            .OrderBy(r => r.DrinkName, StringComparer.Ordinal)
            .ToList();
        return Result<IReadOnlyList<IngredientUsageDto>>.Success(rows);
    }

    /// <summary>Sets how an ingredient is measured, and its pack. Admin only, audited.</summary>
    public async Task<Result<IngredientRowDto>> SetIngredientUnitAsync(Guid ingredientId, GHOST.Domain.Enums.IngredientUnitKind kind, string? packName, decimal? packSize, Guid actorUserId, CancellationToken cancellationToken = default)
    {
        var ingredient = await _products.GetAsync(ingredientId, cancellationToken);
        if (ingredient is null || !ingredient.IsIngredient)
            return Result<IngredientRowDto>.Failure("Ingredient was not found.");
        try
        {
            var before = new { unit = ingredient.Unit, kind = ingredient.UnitKind?.ToString(), pack = ingredient.PackName, size = ingredient.PackSize };
            ingredient.DefineIngredientUnit(kind, packName, packSize);
            _audit.Record(actorUserId, "Ingredient.UnitDefined", "Product", ingredient.Id.ToString(),
                JsonSerializer.Serialize(new { before, after = new { unit = ingredient.Unit, kind = ingredient.UnitKind?.ToString(), pack = ingredient.PackName, size = ingredient.PackSize } }));
            await _unitOfWork.SaveChangesAsync(cancellationToken);
            return Result<IngredientRowDto>.Success(new IngredientRowDto(
                ingredient.Id, ingredient.Name, ingredient.UnitKind?.ToString(), ingredient.Unit,
                ingredient.PackName, ingredient.PackSize, ingredient.StockQuantity, ingredient.AvgCost, ingredient.TrackStock, 0));
        }
        catch (BusinessRuleValidationException ex) { return Result<IngredientRowDto>.Failure(ex.Message); }
    }

    public async Task<IReadOnlyList<DrinkCostDto>> ListDrinkCostsAsync(CancellationToken cancellationToken = default)
    {
        var drinks = (await _products.ListAsync(null, null, cancellationToken)).Where(p => !p.IsIngredient).ToList();
        var recipes = await _store.GetRecipesAsync(drinks.Select(p => p.Id).ToList(), cancellationToken);
        var ingredients = (await _products.GetManyAsync(recipes.Select(r => r.IngredientId).Distinct().ToList(), cancellationToken)).ToDictionary(p => p.Id);
        var result = new List<DrinkCostDto>();
        foreach (var drink in drinks.OrderBy(d => d.Name))
        {
            var lines = recipes.Where(r => r.ProductId == drink.Id && ingredients.ContainsKey(r.IngredientId)).ToList();
            if (lines.Count == 0) continue;
            var dtos = lines.Select(l =>
            {
                var i = ingredients[l.IngredientId];
                return new RecipeLineDto(i.Id, i.Name, i.Unit, l.Quantity, i.AvgCost, decimal.Round(l.Quantity * i.AvgCost, 4, MidpointRounding.AwayFromZero));
            }).OrderBy(d => d.IngredientName).ToList();
            result.Add(new DrinkCostDto(drink.Id, drink.Name, drink.SalePrice, dtos,
                decimal.Round(lines.Sum(l => l.Quantity * ingredients[l.IngredientId].AvgCost), 4, MidpointRounding.AwayFromZero)));
        }
        return result;
    }
}

public sealed record ProductDto2(Guid Id, string Name, string Unit);

/// <summary>One row of the ingredients module: what it is measured in, its pack, its stock, its cost, and where it is used.</summary>
public sealed record IngredientRowDto(
    Guid Id,
    string Name,
    string? UnitKind,
    string Unit,
    string? PackName,
    decimal? PackSize,
    decimal StockQuantity,
    decimal AvgCost,
    bool TrackStock,
    int UsedInDrinks);

/// <summary>One drink that uses an ingredient, with the amount per serving and what that amount costs.</summary>
public sealed record IngredientUsageDto(Guid DrinkId, string DrinkName, decimal Quantity, string Unit, decimal LineCost);
