using System.Text.Json;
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
/// The card the staff open from the sale screen: how the drink is made and what goes into one serving.
/// The whole point is that a Staff token can read it, so it must never carry a cost or a price.
/// </summary>
public sealed class ProductCardTests
{
    private static readonly Guid Admin = Guid.NewGuid();

    private static CatalogHandler Handler(GHOSTDbContext db)
        => new(new CatalogStore(db), new ProductRepository(db), new UnitOfWork(db), new NoAudit());

    [Fact]
    public async Task Card_prefers_the_drink_own_prep_steps_over_its_category_text()
    {
        await using var db = new GHOSTDbContext(new DbContextOptionsBuilder<GHOSTDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString("N")).Options);
        var hot = ProductCategory.Create("مشروبات ساخنة", "coffee", 6);
        hot.SetPrepSteps("نص القسم");
        db.ProductCategories.Add(hot);

        var tea = Product.CreateActive("شاي فتلة", null, null, "مشروبات ساخنة", "كوب", 15m, Admin, trackStock: false);
        tea.SetPrepSteps("فتلة واحدة + مياه مغلية ٢٠٠ مل، سكر حسب الرغبة");
        db.Products.Add(tea);
        await db.SaveChangesAsync();

        var card = await Handler(db).GetProductCardAsync(tea.Id);

        Assert.True(card.IsSuccess, card.Error);
        Assert.Equal("فتلة واحدة + مياه مغلية ٢٠٠ مل، سكر حسب الرغبة", card.Value!.PrepSteps);
    }

    [Fact]
    public void Prep_steps_longer_than_the_limit_are_refused()
    {
        var tea = Product.CreateActive("شاي", null, null, "مشروبات ساخنة", "كوب", 15m, Admin, trackStock: false);
        Assert.Throws<BusinessRuleValidationException>(() => tea.SetPrepSteps(new string('ا', Product.MaxPrepStepsLength + 1)));
        tea.SetPrepSteps("  ");
        Assert.Null(tea.PrepSteps);
    }

    [Fact]
    public async Task Card_shows_the_ingredients_of_one_serving_and_the_prep_steps_of_its_category()
    {
        await using var db = new GHOSTDbContext(new DbContextOptionsBuilder<GHOSTDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString("N")).Options);
        var cold = ProductCategory.Create("مشروبات باردة", "snowflake", 5);
        cold.SetPrepSteps("١. كوب تلج\n٢. الشيكر ٣٠ ثانية\n٣. يتقدم بارد");
        db.ProductCategories.Add(cold);

        var beans = Product.CreateIngredient("بن", "جرام", Admin);
        beans.ApplyMovement(StockMovementType.Purchase, 1000, Admin, "seed", unitCost: 0.5m);
        var cup = Product.CreateIngredient("كوب", "قطعة", Admin);
        cup.ApplyMovement(StockMovementType.Purchase, 100, Admin, "seed", unitCost: 2m);
        var coffee = Product.CreateActive("آيس كوفي", null, null, "مشروبات باردة", "كوب", 40m, Admin, trackStock: false);
        db.Products.AddRange(beans, cup, coffee);
        db.RecipeLines.AddRange(RecipeLine.Create(coffee.Id, beans.Id, 10m), RecipeLine.Create(coffee.Id, cup.Id, 1m));
        await db.SaveChangesAsync();

        var card = await Handler(db).GetProductCardAsync(coffee.Id);

        Assert.True(card.IsSuccess, card.Error);
        Assert.Equal("آيس كوفي", card.Value!.Name);
        Assert.Equal("مشروبات باردة", card.Value.Category);
        Assert.Equal(cold.PrepSteps, card.Value.PrepSteps);
        Assert.Equal(2, card.Value.Ingredients.Count);
        var beansLine = card.Value.Ingredients.Single(i => i.Name == "بن");
        Assert.Equal(10m, beansLine.Quantity);
        Assert.Equal("جرام", beansLine.Unit);

        // The card is the payload a Staff token receives: no cost, no margin, no price anywhere in it.
        var json = JsonSerializer.Serialize(card.Value);
        Assert.DoesNotContain("cost", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("price", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("0.5", json);
        Assert.DoesNotContain("margin", json, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Card_without_a_recipe_or_prep_steps_still_answers()
    {
        await using var db = new GHOSTDbContext(new DbContextOptionsBuilder<GHOSTDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString("N")).Options);
        var cola = Product.CreateActive("كولا", null, null, "مشروبات جاهزة", "علبة", 20m, Admin);
        db.Products.Add(cola);
        await db.SaveChangesAsync();

        var card = await Handler(db).GetProductCardAsync(cola.Id);

        Assert.True(card.IsSuccess, card.Error);
        Assert.Null(card.Value!.PrepSteps);
        Assert.Empty(card.Value.Ingredients);
    }

    [Fact]
    public async Task Card_of_an_unknown_product_is_a_clear_failure()
    {
        await using var db = new GHOSTDbContext(new DbContextOptionsBuilder<GHOSTDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString("N")).Options);
        var card = await Handler(db).GetProductCardAsync(Guid.NewGuid());
        Assert.False(card.IsSuccess);
        Assert.Equal("The product was not found.", card.Error);
    }

    [Fact]
    public async Task Prep_steps_are_saved_on_the_category_and_can_be_cleared()
    {
        await using var db = new GHOSTDbContext(new DbContextOptionsBuilder<GHOSTDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString("N")).Options);
        var hot = ProductCategory.Create("مشروبات ساخنة", "coffee", 6);
        db.ProductCategories.Add(hot);
        await db.SaveChangesAsync();

        var saved = await Handler(db).SetCategoryPrepStepsAsync(hot.Id, "  ماء ٩٠ درجة، ١٨ جرام بن  " + "\n" + "تحريك ٣ مرات  ", Admin);
        Assert.True(saved.IsSuccess, saved.Error);
        Assert.Equal("ماء ٩٠ درجة، ١٨ جرام بن\nتحريك ٣ مرات", saved.Value!.PrepSteps);
        Assert.Equal(saved.Value.PrepSteps, (await db.ProductCategories.FindAsync(hot.Id))!.PrepSteps);

        var cleared = await Handler(db).SetCategoryPrepStepsAsync(hot.Id, "   ", Admin);
        Assert.True(cleared.IsSuccess, cleared.Error);
        Assert.Null(cleared.Value!.PrepSteps);
    }

    [Fact]
    public async Task Prep_steps_longer_than_the_column_are_refused_instead_of_truncated()
    {
        var category = ProductCategory.Create("موهيتو", "martini", 3);
        Assert.Throws<BusinessRuleValidationException>(() => category.SetPrepSteps(new string('ن', ProductCategory.MaxPrepStepsLength + 1)));
    }

    private sealed class NoAudit : IAuditTrail
    {
        public void Record(Guid actorUserId, string action, string entityType, string entityId, string? details = null) { }
    }
}
