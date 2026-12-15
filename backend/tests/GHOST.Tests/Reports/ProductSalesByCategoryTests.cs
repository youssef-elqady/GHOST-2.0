using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace GHOST.Tests.Reports;

/// <summary>
/// The profit page shows one line per activity (play time, drinks, products) and then one net profit line under it, so the
/// activity lines have to add up to the statement they sit above. That only holds if the split is read on the statement's
/// own arithmetic: a refunded invoice keeps its product lines in the split and the statement's refund line takes the money
/// back once, and staff consumption joins at the staff price. These tests hold the split to that, so a screen cannot show
/// three lines that do not reach the net profit printed below them.
/// </summary>
public sealed class ProductSalesByCategoryTests
{
    private static readonly Guid Staff = Guid.NewGuid();
    private static readonly Guid Admin = Guid.NewGuid();
    private static readonly DateTimeOffset From = DateTimeOffset.UtcNow.AddHours(-1);
    private static readonly DateTimeOffset To = DateTimeOffset.UtcNow.AddHours(1);

    private static (GHOSTDbContext Db, Shift Shift, Product Cola, Product Chips) World()
    {
        var db = new GHOSTDbContext(new DbContextOptionsBuilder<GHOSTDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString("N")).Options);
        var shift = new BusinessDay(new DateOnly(2026, 12, 13)).OpenShift(Staff, 1000m);
        db.Shifts.Add(shift);

        var cola = Product.CreateActive("كولا", null, null, "مشروبات غازية", "علبة", 100m, Admin);
        cola.ApplyMovement(StockMovementType.Purchase, 20m, Admin, "بداية", unitCost: 40m);
        var chips = Product.CreateActive("شيبسي", null, null, "سناكس أخرى", "كيس", 50m, Admin);
        chips.ApplyMovement(StockMovementType.Purchase, 20m, Admin, "بداية", unitCost: 20m);
        db.Products.AddRange(cola, chips);
        db.SaveChanges();
        return (db, shift, cola, chips);
    }

    private static async Task AssertSplitReachesTheStatementAsync(GHOSTDbContext db)
    {
        var queries = new ReportQueries(db);
        var rows = await queries.GetProductSalesByCategoryAsync(From, To);
        var statement = (await queries.GetProfitAsync(From, To)).Statement;

        // The three activity lines the page draws are these rows plus the gaming revenue; what has to hold is that the
        // product part of the statement is exactly what the split adds up to.
        Assert.Equal(statement.ProductRevenue + statement.StaffRevenue, rows.Sum(r => r.Revenue));
        Assert.Equal(statement.ProductCost, rows.Sum(r => r.Cost));
    }

    [Fact]
    public async Task Each_category_is_its_own_line_and_the_lines_add_up_to_the_statement()
    {
        var (db, shift, cola, chips) = World();
        await using var _ = db;

        db.Sales.Add(Sale.CheckoutCash(shift, Staff, "GS-2026-1", new[] { new Sale.ProductLine(cola, 2m), new Sale.ProductLine(chips, 1m) }, null, null, $"k-{Guid.NewGuid():N}"));
        await db.SaveChangesAsync();

        var queries = new ReportQueries(db);
        var rows = await queries.GetProductSalesByCategoryAsync(From, To);

        var drinks = Assert.Single(rows, r => r.Category == "مشروبات غازية");
        Assert.Equal(2m, drinks.Units);
        Assert.Equal(200m, drinks.Revenue);
        Assert.Equal(80m, drinks.Cost);

        var snacks = Assert.Single(rows, r => r.Category == "سناكس أخرى");
        Assert.Equal(1m, snacks.Units);
        Assert.Equal(50m, snacks.Revenue);
        Assert.Equal(20m, snacks.Cost);

        await AssertSplitReachesTheStatementAsync(db);
    }

    [Fact]
    public async Task A_refunded_invoice_keeps_its_lines_here_so_the_refund_line_settles_it_once()
    {
        var (db, shift, cola, chips) = World();
        await using var _ = db;

        var sale = Sale.CheckoutCash(shift, Staff, "GS-2026-2", new[] { new Sale.ProductLine(cola, 2m), new Sale.ProductLine(chips, 1m) }, null, null, $"k-{Guid.NewGuid():N}");
        db.Sales.Add(sale);
        await db.SaveChangesAsync();
        sale.RefundAll(Admin, "خطأ في الفاتورة", returnToStock: false, shift,
            new Dictionary<Guid, Product> { [cola.Id] = cola, [chips.Id] = chips }, new HashSet<Guid>());
        await db.SaveChangesAsync();

        var rows = new ReportQueries(db);
        var split = await rows.GetProductSalesByCategoryAsync(From, To);
        Assert.Equal(250m, split.Sum(r => r.Revenue));

        // The statement takes the money back on its own refund line, so the split is not the place to do it again.
        var statement = (await rows.GetProfitAsync(From, To)).Statement;
        Assert.Equal(250m, statement.Refunds);
        Assert.Equal(0m, statement.NetRevenue);
        await AssertSplitReachesTheStatementAsync(db);
    }

    [Fact]
    public async Task Staff_takes_join_at_the_staff_price_and_a_named_persons_take_does_not()
    {
        var (db, shift, cola, _) = World();
        await using var _ = db;

        db.Sales.Add(Sale.CheckoutCash(shift, Staff, "GS-2026-3", new[] { new Sale.ProductLine(cola, 1m) }, null, null, $"k-{Guid.NewGuid():N}"));
        db.StaffConsumptions.Add(StaffConsumption.Record(Staff, cola.Id, 1m, unitPrice: 60m, unitCost: 40m, DateTimeOffset.UtcNow, Admin, shift.Id));
        // The owner's children (11 Dec 2026) take goods too: a debt on a named person, never revenue.
        db.StaffConsumptions.Add(StaffConsumption.RecordForPerson(Guid.NewGuid(), cola.Id, 3m, unitPrice: 100m, unitCost: 40m, DateTimeOffset.UtcNow, Admin, shift.Id));
        await db.SaveChangesAsync();

        var queries = new ReportQueries(db);
        var drinks = Assert.Single(await queries.GetProductSalesByCategoryAsync(From, To), r => r.Category == "مشروبات غازية");
        Assert.Equal(2m, drinks.Units);
        Assert.Equal(160m, drinks.Revenue);
        Assert.Equal(80m, drinks.Cost);

        await AssertSplitReachesTheStatementAsync(db);
    }

}
