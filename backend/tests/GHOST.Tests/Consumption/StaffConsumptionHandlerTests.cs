using GHOST.Application.Consumption;
using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Infrastructure.Identity;
using GHOST.Infrastructure.Persistence;
using GHOST.Infrastructure.Persistence.Repositories;
using Microsoft.EntityFrameworkCore;

namespace GHOST.Tests.Consumption;

/// <summary>Staff consumption on a real (in-memory) database: stock drops when staff take something and comes back when the Admin reverses it.</summary>
public sealed class StaffConsumptionHandlerTests
{
    private static readonly Guid Admin = Guid.NewGuid();
    private static readonly Guid Staff = Guid.NewGuid();

    private static (GHOSTDbContext db, StaffConsumptionHandler handler) Build(Product product)
    {
        var db = new GHOSTDbContext(new DbContextOptionsBuilder<GHOSTDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString("N")).Options);
        db.Users.Add(new ApplicationUser { Id = Staff, UserName = "s", FullName = "موظف" });
        db.Products.Add(product);
        db.SaveChanges();
        return (db, new StaffConsumptionHandler(new ProductRepository(db), new MoneyLedgerRepository(db), new ShiftRepository(db), new UnitOfWork(db)));
    }

    private static Product Stocked(decimal price, decimal qty)
    {
        var p = Product.CreateActive("كولا", null, null, "مشروبات", "علبة", price, Admin);
        p.ApplyMovement(StockMovementType.Purchase, qty, Admin, "رصيد", unitCost: 5m);
        return p;
    }

    [Fact]
    public async Task Reversal_PutsTheStockBack()
    {
        var cola = Stocked(20m, 10m);
        var (db, handler) = Build(cola);
        await using var _ = db;

        var taken = await handler.RecordAsync(new RecordConsumptionCommand(Staff, Staff, cola.Id, 2m, null, null));
        Assert.True(taken.IsSuccess, taken.Error);
        Assert.Equal(8m, taken.Value!.StockAfter);

        var reversed = await handler.ReverseAsync(new ReverseConsumptionCommand(Admin, taken.Value.Id, "خطأ"));
        Assert.True(reversed.IsSuccess, reversed.Error);
        Assert.Equal(10m, reversed.Value!.StockAfter);
        Assert.Equal(10m, db.Products.Single().StockQuantity);
    }

    [Fact]
    public async Task ProductWithNoPrice_CannotBeChargedToStaff()
    {
        var cola = Stocked(20m, 10m);
        var unpriced = Product.CreatePendingPricing("منتج بلا سعر", null, "مشروبات", "علبة", Admin);
        var (db, handler) = Build(cola);
        await using var _ = db;
        db.Products.Add(unpriced);
        db.SaveChanges();

        var result = await handler.RecordAsync(new RecordConsumptionCommand(Staff, Staff, unpriced.Id, 1m, null, null));

        Assert.False(result.IsSuccess);
        Assert.Contains("no price", result.Error);
        Assert.Empty(db.StaffConsumptions);
    }

    [Fact]
    public async Task Record_DropsStock()
    {
        var cola = Stocked(20m, 10m);
        var (db, handler) = Build(cola);
        await using var _ = db;
        var r = await handler.RecordAsync(new RecordConsumptionCommand(Staff, Staff, cola.Id, 3m, null, null));
        Assert.True(r.IsSuccess, r.Error);
        Assert.Equal(7m, db.Products.Single().StockQuantity);
    }

    [Fact]
    public async Task Reverse_Twice_IsRefused_AndStockStaysPut()
    {
        var cola = Stocked(20m, 10m);
        var (db, handler) = Build(cola);
        await using var _ = db;
        var taken = await handler.RecordAsync(new RecordConsumptionCommand(Staff, Staff, cola.Id, 3m, null, null));
        await handler.ReverseAsync(new ReverseConsumptionCommand(Admin, taken.Value!.Id, null));
        var again = await handler.ReverseAsync(new ReverseConsumptionCommand(Admin, taken.Value!.Id, null));
        Assert.False(again.IsSuccess);
        Assert.Equal(10m, db.Products.Single().StockQuantity);
    }

    [Fact]
    public async Task Record_RefusesMoreThanStock_AndWritesNoRow()
    {
        var cola = Stocked(20m, 10m);
        var (db, handler) = Build(cola);
        await using var _ = db;
        var r = await handler.RecordAsync(new RecordConsumptionCommand(Staff, Staff, cola.Id, 11m, null, null));
        Assert.False(r.IsSuccess);
        Assert.Empty(db.StaffConsumptions);
        Assert.Equal(10m, db.Products.Single().StockQuantity);
    }
}
