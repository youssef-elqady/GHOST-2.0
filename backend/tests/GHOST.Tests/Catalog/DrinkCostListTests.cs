using GHOST.Application.Abstractions.Auditing;
using GHOST.Application.Catalog;
using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Infrastructure.Persistence;
using GHOST.Infrastructure.Persistence.Repositories;
using Microsoft.EntityFrameworkCore;

namespace GHOST.Tests.Catalog;

public sealed class DrinkCostListTests
{
    private static readonly Guid Admin = Guid.NewGuid();

    [Fact]
    public async Task Every_recipe_drink_shows_its_cost_and_the_lines_add_up_to_it()
    {
        await using var db = new GHOSTDbContext(new DbContextOptionsBuilder<GHOSTDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString("N")).Options);
        var beans = Product.CreateIngredient("Beans", "g", Admin);
        beans.ApplyMovement(StockMovementType.Purchase, 1000, Admin, "seed", unitCost: 0.5m);
        var cup = Product.CreateIngredient("Cup", "pcs", Admin);
        cup.ApplyMovement(StockMovementType.Purchase, 100, Admin, "seed", unitCost: 2m);
        var coffee = Product.CreateActive("Iced coffee", null, null, "Cold", "cup", 40m, Admin, trackStock: false);
        var cola = Product.CreateActive("Cola", null, null, "Cold", "can", 20m, Admin);
        db.Products.AddRange(beans, cup, coffee, cola);
        db.RecipeLines.AddRange(RecipeLine.Create(coffee.Id, beans.Id, 10m), RecipeLine.Create(coffee.Id, cup.Id, 1m));
        await db.SaveChangesAsync();
        var handler = new CatalogHandler(new CatalogStore(db), new ProductRepository(db), new UnitOfWork(db), new NoAudit());

        var list = await handler.ListDrinkCostsAsync();

        var drink = Assert.Single(list);            // Cola has no recipe, so it is not listed.
        Assert.Equal("Iced coffee", drink.Name);
        Assert.Equal(7m, drink.TotalCost);          // 10 x 0.5 + 1 x 2: the same number a sale freezes (Fix A).
        Assert.Equal(drink.TotalCost, drink.Lines.Sum(l => l.LineCost));
        Assert.Equal(2, drink.Lines.Count);
    }

    private sealed class NoAudit : IAuditTrail
    {
        public void Record(Guid actorUserId, string action, string entityType, string entityId, string? details = null) { }
    }
}
