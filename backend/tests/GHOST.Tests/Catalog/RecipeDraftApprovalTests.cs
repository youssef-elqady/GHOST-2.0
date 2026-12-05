using GHOST.Application.Abstractions.Auditing;
using GHOST.Application.Catalog;
using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Infrastructure.Persistence;
using GHOST.Infrastructure.Persistence.Repositories;
using Microsoft.EntityFrameworkCore;

namespace GHOST.Tests.Catalog;

/// <summary>
/// Owner, 6 Dec 2026: recipes load as DRAFTS. A draft deducts nothing on a sale; only an Approved recipe draws from the
/// materials. Any edit returns an approved recipe to draft, and removing the last line clears the state.
/// </summary>
public sealed class RecipeDraftApprovalTests
{
    private static readonly Guid Admin = Guid.NewGuid();

    private static async Task<(GHOSTDbContext db, CatalogHandler handler, RecordingAudit audit, Product coffee, Product beans)> Build()
    {
        var db = new GHOSTDbContext(new DbContextOptionsBuilder<GHOSTDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString("N")).Options);
        var beans = Product.CreateIngredient("Beans", "g", Admin);
        beans.ApplyMovement(StockMovementType.Purchase, 1000, Admin, "seed", unitCost: 0.5m);
        var coffee = Product.CreateActive("Iced coffee", null, null, "Cold", "cup", 40m, Admin, trackStock: false);
        db.Products.AddRange(beans, coffee);
        await db.SaveChangesAsync();
        var audit = new RecordingAudit();
        var handler = new CatalogHandler(new CatalogStore(db), new ProductRepository(db), new UnitOfWork(db), audit);
        return (db, handler, audit, coffee, beans);
    }

    [Fact]
    public async Task Adding_a_line_makes_the_recipe_a_draft_and_approval_sets_who_and_when()
    {
        var (db, handler, audit, coffee, beans) = await Build();
        await using var _ = db;

        var added = await handler.SetRecipeLineAsync(coffee.Id, beans.Id, 10m, Admin);
        Assert.True(added.IsSuccess, added.Error);
        Assert.Equal(nameof(RecipeStatus.Draft), added.Value!.RecipeStatus);

        var approved = await handler.ApproveRecipeAsync(coffee.Id, Admin);
        Assert.True(approved.IsSuccess, approved.Error);
        Assert.Equal(nameof(RecipeStatus.Approved), approved.Value!.RecipeStatus);
        Assert.NotNull(approved.Value!.RecipeApprovedAtUtc);
        Assert.Contains(audit.Rows, r => r.Action == "Recipe.Approved" && r.EntityId == coffee.Id.ToString());
    }

    [Fact]
    public async Task Editing_an_approved_recipe_returns_it_to_draft_so_a_changed_recipe_never_deducts_unweighed()
    {
        var (db, handler, audit, coffee, beans) = await Build();
        await using var _ = db;
        Assert.True((await handler.SetRecipeLineAsync(coffee.Id, beans.Id, 10m, Admin)).IsSuccess);
        Assert.True((await handler.ApproveRecipeAsync(coffee.Id, Admin)).IsSuccess);

        var edited = await handler.SetRecipeLineAsync(coffee.Id, beans.Id, 12m, Admin);

        Assert.True(edited.IsSuccess, edited.Error);
        Assert.Equal(nameof(RecipeStatus.Draft), edited.Value!.RecipeStatus);
        Assert.Null(edited.Value!.RecipeApprovedAtUtc);
        Assert.Contains(audit.Rows, r => r.Action == "Recipe.Drafted" && r.EntityId == coffee.Id.ToString());
    }

    [Fact]
    public async Task Removing_the_last_line_clears_the_recipe_state()
    {
        var (db, handler, _, coffee, beans) = await Build();
        await using var _ = db;
        Assert.True((await handler.SetRecipeLineAsync(coffee.Id, beans.Id, 10m, Admin)).IsSuccess);
        Assert.True((await handler.ApproveRecipeAsync(coffee.Id, Admin)).IsSuccess);

        var removed = await handler.RemoveRecipeLineAsync(coffee.Id, beans.Id, Admin);

        Assert.True(removed.IsSuccess, removed.Error);
        Assert.Equal(nameof(RecipeStatus.None), removed.Value!.RecipeStatus);
        Assert.Empty(removed.Value!.Lines);
    }

    [Fact]
    public async Task A_drink_with_no_lines_cannot_be_approved()
    {
        var (db, handler, _, coffee, _) = await Build();
        await using var __ = db;

        var result = await handler.ApproveRecipeAsync(coffee.Id, Admin);

        Assert.False(result.IsSuccess);
        Assert.Contains("no recipe lines", result.Error);
    }

    [Fact]
    public async Task An_ingredient_cannot_be_approved_as_a_recipe()
    {
        var (db, handler, _, _, beans) = await Build();
        await using var __ = db;

        var result = await handler.ApproveRecipeAsync(beans.Id, Admin);

        Assert.False(result.IsSuccess);
        Assert.Contains("ingredient", result.Error);
    }

    /// <summary>The sale reads only approved recipes; the admin screens still see every line of a draft.</summary>
    [Fact]
    public async Task The_store_returns_lines_only_for_approved_recipes()
    {
        var (db, handler, _, coffee, beans) = await Build();
        await using var __ = db;
        var store = new CatalogStore(db);
        Assert.True((await handler.SetRecipeLineAsync(coffee.Id, beans.Id, 10m, Admin)).IsSuccess);

        Assert.Empty(await store.GetApprovedRecipesAsync(new[] { coffee.Id }));
        Assert.Single(await store.GetRecipesAsync(new[] { coffee.Id }));

        Assert.True((await handler.ApproveRecipeAsync(coffee.Id, Admin)).IsSuccess);

        Assert.Single(await store.GetApprovedRecipesAsync(new[] { coffee.Id }));
    }

    private sealed class RecordingAudit : IAuditTrail
    {
        public List<(string Action, string EntityId)> Rows = new();
        public void Record(Guid actorUserId, string action, string entityType, string entityId, string? details = null)
            => Rows.Add((action, entityId));
    }
}
