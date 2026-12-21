using GHOST.Application.Consumption;
using GHOST.Application.Seeding;
using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Infrastructure.Identity;
using GHOST.Infrastructure.Persistence;
using GHOST.Infrastructure.Persistence.Repositories;
using Microsoft.EntityFrameworkCore;

namespace GHOST.Tests.Consumption;

/// <summary>
/// The three methods whose lookups were rewritten so the local is assigned before it is tested (mutation option B) have to
/// behave exactly as they did. These pin the two branches each rewrite could have moved: the key that is absent and the
/// key that is present, on both sides of the lookup.
/// </summary>
public sealed class RestructuredLookupTests
{
    private static readonly Guid Admin = Guid.NewGuid();
    private static readonly Guid Staff = Guid.NewGuid();

    private static (GHOSTDbContext db, StaffConsumptionHandler handler) Build(Product product)
    {
        var db = new GHOSTDbContext(new DbContextOptionsBuilder<GHOSTDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString("N")).Options);
        db.Users.Add(new ApplicationUser { Id = Staff, UserName = "s", FullName = "موظف" });
        db.Products.Add(product);
        db.SaveChanges();
        return (db, new StaffConsumptionHandler(new ProductRepository(db), new MoneyLedgerRepository(db), new ShiftRepository(db), new UnitOfWork(db), StockGates.Open));
    }

    private static Product Stocked(decimal price, decimal qty)
    {
        var p = Product.CreateActive("كولا", null, null, "مشروبات", "علبة", price, Admin);
        p.ApplyMovement(StockMovementType.Purchase, qty, Admin, "رصيد", unitCost: 5m);
        return p;
    }

    /// <summary>The key is present the second time, and it must hand back the first row rather than charge again.</summary>
    [Fact]
    public async Task The_same_key_twice_hands_back_the_first_take()
    {
        var cola = Stocked(20m, 10m);
        var (db, handler) = Build(cola);
        await using var _ = db;

        var first = await handler.RecordAsync(new RecordConsumptionCommand(Staff, Staff, cola.Id, 2m, null, null, "rc-key-same"));
        var second = await handler.RecordAsync(new RecordConsumptionCommand(Staff, Staff, cola.Id, 2m, null, null, "rc-key-same"));

        Assert.True(first.IsSuccess, first.Error);
        Assert.True(second.IsSuccess, second.Error);
        Assert.Equal(first.Value!.Id, second.Value!.Id);
        Assert.Equal(8m, db.Products.Single().StockQuantity);
    }

    /// <summary>No key means no dedupe: two takes of the same drink are two rows and two movements.</summary>
    [Fact]
    public async Task No_key_twice_is_two_takes()
    {
        var cola = Stocked(20m, 10m);
        var (db, handler) = Build(cola);
        await using var _ = db;

        var first = await handler.RecordAsync(new RecordConsumptionCommand(Staff, Staff, cola.Id, 2m, null, null));
        var second = await handler.RecordAsync(new RecordConsumptionCommand(Staff, Staff, cola.Id, 2m, null, null));

        Assert.True(first.IsSuccess, first.Error);
        Assert.True(second.IsSuccess, second.Error);
        Assert.NotEqual(first.Value!.Id, second.Value.Id);
        Assert.Equal(6m, db.Products.Single().StockQuantity);
    }

    private static VenueSeed Seed(params (string Name, string? Prep)[] products)
        => new(1, null, null, products.Select(p => new SeedProduct(p.Name, "فريش", null, null, null, p.Prep)).ToList(), null, null);

    /// <summary>The product exists in the database with no text yet: that is a change, not a miss.</summary>
    [Fact]
    public void A_product_whose_stored_text_is_null_is_refreshed()
    {
        var plan = VenueSeedPlanner.PlanPrepStepRefresh(
            Seed(("شاي", "الخطوات:\n1. حط الفتلة.")),
            new Dictionary<string, string?> { ["شاي"] = null });

        Assert.Single(plan);
    }

    /// <summary>The database's own spelling matches after folding, so the row is found rather than treated as new.</summary>
    [Fact]
    public void A_name_spelled_differently_in_the_database_still_matches()
    {
        var plan = VenueSeedPlanner.PlanPrepStepRefresh(
            Seed(("آيس كوفي", "الخطوات:\n1. ذوّب النسكافيه.")),
            new Dictionary<string, string?> { ["ايس  كوفي"] = "قديم" });

        Assert.Single(plan);
    }
}
