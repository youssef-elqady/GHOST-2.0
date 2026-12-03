using GHOST.Application.Abstractions.Auditing;
using GHOST.Application.Catalog;
using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Domain.Exceptions;
using GHOST.Infrastructure.Persistence;
using GHOST.Infrastructure.Persistence.Repositories;
using Microsoft.EntityFrameworkCore;

namespace GHOST.Tests.Catalog;

/// <summary>
/// The owner's ruling of 3 Dec 22:46: an ingredient is measured in its own base unit (grams, millilitres, pieces) and may
/// carry a pack (a carton of one litre, a pack of 250 g, a jar of 500 g). Stock, cost and every recipe line are in that
/// base unit, so milk by the carton and sugar by the kilo never get counted in two units at once.
/// </summary>
public sealed class IngredientUnitTests
{
    private static readonly Guid Admin = Guid.NewGuid();

    [Theory]
    [InlineData(IngredientUnitKind.Weight, "جم")]
    [InlineData(IngredientUnitKind.Volume, "مل")]
    [InlineData(IngredientUnitKind.Piece, "قطعة")]
    public void An_ingredient_takes_its_base_unit_from_its_kind(IngredientUnitKind kind, string expectedUnit)
    {
        var ingredient = Product.CreateIngredient("مكوّن", "قديم", Admin, kind);

        Assert.Equal(kind, ingredient.UnitKind);
        Assert.Equal(expectedUnit, ingredient.Unit);
        Assert.True(ingredient.IsIngredient);
    }

    [Fact]
    public void Milk_by_the_litre_carton_keeps_its_stock_in_millilitres()
    {
        var milk = Product.CreateIngredient("لبن", "", Admin, IngredientUnitKind.Volume);

        milk.DefineIngredientUnit(IngredientUnitKind.Volume, "كرتونة", 1000m);

        Assert.Equal("مل", milk.Unit);
        Assert.Equal("كرتونة", milk.PackName);
        Assert.Equal(1000m, milk.PackSize);
    }

    [Fact]
    public void Tea_by_the_250_gram_pack_and_honey_by_the_500_gram_jar()
    {
        var tea = Product.CreateIngredient("شاي", "", Admin, IngredientUnitKind.Weight);
        tea.DefineIngredientUnit(IngredientUnitKind.Weight, "باكو", 250m);
        var honey = Product.CreateIngredient("عسل", "", Admin, IngredientUnitKind.Weight);
        honey.DefineIngredientUnit(IngredientUnitKind.Weight, "برطمان", 500m);

        Assert.Equal(("جم", 250m), (tea.Unit, tea.PackSize!.Value));
        Assert.Equal(("جم", 500m), (honey.Unit, honey.PackSize!.Value));
    }

    [Fact]
    public void Sugar_sold_by_the_kilo_is_still_kept_in_grams_with_no_pack()
    {
        var sugar = Product.CreateIngredient("سكر", "", Admin, IngredientUnitKind.Weight);

        sugar.DefineIngredientUnit(IngredientUnitKind.Weight, null, null);

        Assert.Equal("جم", sugar.Unit);
        Assert.Null(sugar.PackName);
        Assert.Null(sugar.PackSize);
    }

    [Fact]
    public void A_sellable_product_cannot_be_given_an_ingredient_unit()
    {
        var cola = Product.CreateActive("كولا", null, null, "مشروبات", "علبة", 20m, Admin);

        var ex = Assert.Throws<BusinessRuleValidationException>(() => cola.DefineIngredientUnit(IngredientUnitKind.Piece, null, null));

        Assert.Contains("Only an ingredient", ex.Message);
    }

    [Fact]
    public void An_invalid_unit_kind_is_refused_rather_than_stored()
    {
        var ingredient = Product.CreateIngredient("مكوّن", "", Admin, IngredientUnitKind.Weight);

        Assert.Throws<BusinessRuleValidationException>(() => ingredient.DefineIngredientUnit((IngredientUnitKind)99, null, null));
    }

    [Fact]
    public void An_ingredient_without_a_kind_keeps_working_exactly_as_before()
    {
        var old = Product.CreateIngredient("مكوّن قديم", "كجم", Admin);

        Assert.Null(old.UnitKind);
        Assert.Equal("كجم", old.Unit);
    }

    [Fact]
    public async Task The_module_lists_every_ingredient_with_its_unit_pack_stock_and_where_it_is_used()
    {
        await using var db = NewDb();
        var milk = Product.CreateIngredient("لبن", "", Admin, IngredientUnitKind.Volume);
        milk.DefineIngredientUnit(IngredientUnitKind.Volume, "كرتونة", 1000m);
        milk.ApplyMovement(StockMovementType.Purchase, 4000m, Admin, "توريد", unitCost: 0.03m);
        var coffee = Product.CreateActive("قهوة باللبن", null, null, "مشروبات", "كوب", 45m, Admin, trackStock: false);
        var tea = Product.CreateActive("شاي", null, null, "مشروبات", "كوب", 15m, Admin, trackStock: false);
        db.Products.AddRange(milk, coffee, tea);
        db.RecipeLines.Add(RecipeLine.Create(coffee.Id, milk.Id, 150m));
        await db.SaveChangesAsync();
        var handler = new CatalogHandler(new CatalogStore(db), new ProductRepository(db), new UnitOfWork(db), new NoAudit());

        var rows = await handler.ListIngredientsAsync();

        var row = Assert.Single(rows);
        Assert.Equal("لبن", row.Name);
        Assert.Equal("Volume", row.UnitKind);
        Assert.Equal("مل", row.Unit);
        Assert.Equal(("كرتونة", 1000m), (row.PackName!, row.PackSize!.Value));
        Assert.Equal(4000m, row.StockQuantity);
        Assert.Equal(1, row.UsedInDrinks);
    }

    [Fact]
    public async Task An_ingredient_says_which_drinks_use_it_and_how_much_each_one_costs()
    {
        await using var db = NewDb();
        var milk = Product.CreateIngredient("لبن", "", Admin, IngredientUnitKind.Volume);
        milk.DefineIngredientUnit(IngredientUnitKind.Volume, "كرتونة", 1000m);
        milk.ApplyMovement(StockMovementType.Purchase, 1000m, Admin, "توريد", unitCost: 0.05m);
        var coffee = Product.CreateActive("قهوة باللبن", null, null, "مشروبات", "كوب", 45m, Admin, trackStock: false);
        var tea = Product.CreateActive("شاي", null, null, "مشروبات", "كوب", 15m, Admin, trackStock: false);
        db.Products.AddRange(milk, coffee, tea);
        db.RecipeLines.Add(RecipeLine.Create(coffee.Id, milk.Id, 200m));
        await db.SaveChangesAsync();
        var handler = new CatalogHandler(new CatalogStore(db), new ProductRepository(db), new UnitOfWork(db), new NoAudit());

        var result = await handler.GetIngredientUsageAsync(milk.Id);

        Assert.True(result.IsSuccess, result.Error);
        var used = Assert.Single(result.Value!);
        Assert.Equal("قهوة باللبن", used.DrinkName);
        Assert.Equal(200m, used.Quantity);
        Assert.Equal("مل", used.Unit);
        Assert.Equal(10m, used.LineCost); // 200 x 0.05
    }

    [Fact]
    public async Task Defining_the_unit_is_audited_and_refused_for_a_product_that_is_not_an_ingredient()
    {
        await using var db = NewDb();
        var milk = Product.CreateIngredient("لبن", "كجم", Admin);
        var cola = Product.CreateActive("كولا", null, null, "مشروبات", "علبة", 20m, Admin);
        db.Products.AddRange(milk, cola);
        await db.SaveChangesAsync();
        var audit = new RecordingAudit();
        var handler = new CatalogHandler(new CatalogStore(db), new ProductRepository(db), new UnitOfWork(db), audit);

        var ok = await handler.SetIngredientUnitAsync(milk.Id, IngredientUnitKind.Volume, "كرتونة", 1000m, Admin);
        var refused = await handler.SetIngredientUnitAsync(cola.Id, IngredientUnitKind.Piece, null, null, Admin);

        Assert.True(ok.IsSuccess, ok.Error);
        Assert.False(refused.IsSuccess);
        Assert.Equal("Ingredient.UnitDefined", Assert.Single(audit.Actions));
        var stored = await new ProductRepository(db).GetAsync(milk.Id);
        Assert.Equal(IngredientUnitKind.Volume, stored!.UnitKind);
        Assert.Equal("مل", stored.Unit);
    }

    private static GHOSTDbContext NewDb() => new(new DbContextOptionsBuilder<GHOSTDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString("N")).Options);

    private sealed class NoAudit : IAuditTrail
    {
        public void Record(Guid actorUserId, string action, string entityType, string entityId, string? details = null) { }
    }

    private sealed class RecordingAudit : IAuditTrail
    {
        public List<string> Actions { get; } = new();
        public void Record(Guid actorUserId, string action, string entityType, string entityId, string? details = null) => Actions.Add(action);
    }
}
