using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace GHOST.Tests.Reports;

/// <summary>
/// Owner, 6 Dec 2026: "الدين ميتحسبش مع الارباح لحين تحصيله... الفلوس اللي اتحصلت هي اللي تتحسب مع الارباح". Revenue stays
/// recognised at the sale, so the statement does not change; what was missing is the debt itself, visible beside the
/// statement, outside revenue and outside profit, until the customer pays it.
/// </summary>
public sealed class DebtOutsideRevenueTests
{
    private static readonly Guid Staff = Guid.NewGuid();
    private static readonly Guid Admin = Guid.NewGuid();
    private static readonly DateTimeOffset From = DateTimeOffset.UtcNow.AddHours(-1);
    private static readonly DateTimeOffset To = DateTimeOffset.UtcNow.AddHours(1);

    private static (GHOSTDbContext db, Shift shift, Product cola) World()
    {
        var db = new GHOSTDbContext(new DbContextOptionsBuilder<GHOSTDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString("N")).Options);
        var shift = new BusinessDay(new DateOnly(2026, 12, 6)).OpenShift(Staff, 100m);
        db.Shifts.Add(shift);
        var cola = Product.CreateActive("كولا", null, null, "مشروبات", "علبة", 20m, Admin);
        cola.ApplyMovement(StockMovementType.Purchase, 10m, Admin, "بداية", unitCost: 5m);
        db.Products.Add(cola);
        db.SaveChanges();
        return (db, shift, cola);
    }

    [Fact]
    public async Task What_the_customer_still_owes_is_shown_beside_the_statement_and_never_inside_it()
    {
        var (db, shift, cola) = World();
        await using var __ = db;
        // Two colas at 20 = 40, of which 30 came in: 10 is owed.
        var sale = Sale.CheckoutCash(shift, Staff, "GS-2026-5", new[] { new Sale.ProductLine(cola, 2m) },
            null, null, "k-debt-1", 30m, "أحمد", allowDebt: true);
        db.Sales.Add(sale);
        await db.SaveChangesAsync();

        var statement = (await new ReportQueries(db).GetProfitAsync(From, To)).Statement;

        Assert.Equal(10m, statement.OutstandingDebt);
        // Revenue is unchanged: the invoice counts at its total, as the owner decided.
        Assert.Equal(40m, statement.GrossRevenue);
        Assert.Equal(40m, statement.NetRevenue);
        // And the debt is not in the profit: 40 revenue − 10 cost of goods = 30, with the 10 nowhere in it.
        Assert.Equal(30m, statement.GrossProfit);
        Assert.Equal(30m, statement.NetProfit);
    }

    [Fact]
    public async Task A_fully_paid_invoice_leaves_nothing_owed()
    {
        var (db, shift, cola) = World();
        await using var __ = db;
        db.Sales.Add(Sale.CheckoutCash(shift, Staff, "GS-2026-6", new[] { new Sale.ProductLine(cola, 1m) },
            null, null, "k-debt-2"));
        await db.SaveChangesAsync();

        var statement = (await new ReportQueries(db).GetProfitAsync(From, To)).Statement;

        Assert.Equal(0m, statement.OutstandingDebt);
    }

    [Fact]
    public async Task Once_the_customer_pays_the_debt_is_no_longer_owed_and_the_profit_does_not_move()
    {
        var (db, shift, cola) = World();
        await using var __ = db;
        var sale = Sale.CheckoutCash(shift, Staff, "GS-2026-7", new[] { new Sale.ProductLine(cola, 2m) },
            null, null, "k-debt-3", 30m, "أحمد", allowDebt: true);
        db.Sales.Add(sale);
        await db.SaveChangesAsync();
        var before = (await new ReportQueries(db).GetProfitAsync(From, To)).Statement;

        sale.ApplyDebtPayment(10m);
        await db.SaveChangesAsync();
        var after = (await new ReportQueries(db).GetProfitAsync(From, To)).Statement;

        Assert.Equal(10m, before.OutstandingDebt);
        Assert.Equal(0m, after.OutstandingDebt);
        Assert.Equal(before.NetProfit, after.NetProfit);
        Assert.Equal(before.NetRevenue, after.NetRevenue);
    }
}
