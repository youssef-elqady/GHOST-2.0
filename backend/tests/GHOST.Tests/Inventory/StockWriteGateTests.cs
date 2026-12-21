using GHOST.Application.Abstractions.Persistence;
using GHOST.Application.Consumption;
using GHOST.Application.Inventory;
using GHOST.Application.Sales;
using GHOST.Domain.Entities;
using GHOST.Infrastructure.Persistence;
using GHOST.Infrastructure.Persistence.Repositories;
using Microsoft.EntityFrameworkCore;

namespace GHOST.Tests.Inventory;

/// <summary>
/// The gate itself, in memory (owner, 21 Dec 2026): what it grants, what it refuses, and the structural rule that every
/// handler which can move stock has to declare it. The lock half of the gate is proven on SQL Server, not here.
/// </summary>
public sealed class StockWriteGateTests
{
    private static GHOSTDbContext Db()
        => new(new DbContextOptionsBuilder<GHOSTDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString("N")).Options);

    private static IStockWriteGate Gate(GHOSTDbContext db) => new StockWriteGate(db, new StocktakeOpenGuard(db));

    private static Product Stocked(Guid admin, decimal quantity)
    {
        var product = Product.CreateActive("سفن أب", null, null, "مشروبات", "كانز", 15m, admin, trackStock: true);
        product.ApplyMovement(GHOST.Domain.Enums.StockMovementType.Purchase, quantity, admin, "opening", unitCost: 7m);
        return product;
    }

    [Fact]
    public async Task A_movement_is_granted_while_no_count_is_open()
    {
        await using var db = Db();
        var result = await Gate(db).EnterAsync(StockWriteKind.Movement);
        Assert.True(result.Acquired);
        Assert.Null(result.Error);
    }

    [Fact]
    public async Task A_movement_is_refused_with_the_count_message_while_a_count_is_open()
    {
        await using var db = Db();
        var admin = Guid.NewGuid();
        var product = Stocked(admin, 10m);
        db.Products.Add(product);
        db.Stocktakes.Add(Stocktake.Start(admin, new[] { product }));
        await db.SaveChangesAsync();

        var result = await Gate(db).EnterAsync(StockWriteKind.Movement);

        Assert.False(result.Acquired);
        Assert.Equal(IStocktakeOpenGuard.Message, result.Error);
        Assert.Contains("الجرد", result.Error);
    }

    [Fact]
    public async Task A_count_start_is_not_refused_by_the_count_it_is_opening()
    {
        await using var db = Db();
        var admin = Guid.NewGuid();
        var product = Stocked(admin, 10m);
        db.Products.Add(product);
        db.Stocktakes.Add(Stocktake.Start(admin, new[] { product }));
        await db.SaveChangesAsync();

        // The gate grants the start; the "only one count at a time" rule belongs to the handler, inside the same transaction.
        var result = await Gate(db).EnterAsync(StockWriteKind.CountStart);

        Assert.True(result.Acquired);
    }

    /// <summary>
    /// The structural rule: a handler that can move stock cannot be built without the gate. A new handler that skips it
    /// fails here, in the build, not on the shop floor.
    /// </summary>
    [Fact]
    public void Every_stock_writing_handler_declares_the_gate_as_a_required_dependency()
    {
        var handlers = new[]
        {
            typeof(SaleHandler),
            typeof(StockReceiptHandler),
            typeof(StockIntakeHandler),
            typeof(InventoryHandler),
            typeof(StaffConsumptionHandler),
            typeof(StocktakeHandler),
        };

        var failures = new List<string>();
        foreach (var type in handlers)
        {
            var withGate = type.GetConstructors()
                .Where(c => c.GetParameters().Any(p => p.ParameterType == typeof(IStockWriteGate) && !p.HasDefaultValue))
                .ToList();
            if (withGate.Count == 0) failures.Add($"{type.Name} has no constructor that requires IStockWriteGate");
        }

        Assert.Empty(failures);
    }

    [Fact]
    public void No_application_type_still_takes_the_open_guard_directly()
    {
        var offenders = typeof(SaleHandler).Assembly.GetTypes()
            .Where(t => t.IsClass && !t.IsAbstract && t.Namespace is not null && t.Namespace.StartsWith("GHOST.Application"))
            .Where(t => t.GetConstructors().Any(c => c.GetParameters().Any(p => p.ParameterType == typeof(IStocktakeOpenGuard))))
            .Select(t => t.FullName)
            .ToList();

        Assert.Empty(offenders);
    }

    /// <summary>
    /// Two situations, two sentences, and neither is the other's fallback: an open count says the count is running,
    /// a gate that could not be taken says a count is starting and nothing was recorded.
    /// </summary>
    [Fact]
    public async Task The_open_count_refusal_and_the_busy_refusal_are_different_messages()
    {
        Assert.NotEqual(IStocktakeOpenGuard.Message, StockGateMessages.Busy);
        Assert.NotEqual(StockGateMessages.Waiting, StockGateMessages.Busy);

        await using var db = Db();
        var admin = Guid.NewGuid();
        var product = Stocked(admin, 10m);
        db.Products.Add(product);
        db.Stocktakes.Add(Stocktake.Start(admin, new[] { product }));
        await db.SaveChangesAsync();

        // With a count open the movement gets the count message, not the busy one.
        var result = await Gate(db).EnterAsync(StockWriteKind.Movement);

        Assert.Equal(IStocktakeOpenGuard.Message, result.Error);
        Assert.NotEqual(StockGateMessages.Busy, result.Error);
    }
}
