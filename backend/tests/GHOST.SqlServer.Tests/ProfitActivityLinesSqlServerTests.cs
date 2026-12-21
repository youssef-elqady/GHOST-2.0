using GHOST.Application.Consumption;
using GHOST.Application.Expenses;
using GHOST.Application.Reports;
using GHOST.Application.Sales;
using GHOST.Application.Sessions;
using GHOST.Application.Sessions.StartSession;
using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Infrastructure.Persistence;
using GHOST.Infrastructure.Persistence.Repositories;
using Microsoft.EntityFrameworkCore;

namespace GHOST.SqlServer.Tests;

/// <summary>
/// The profit page draws its activity lines from the server now, so the arithmetic those lines promise has to be proven on
/// a real SQL Server, on a period that carries everything at once: a discount, a refund that put the goods back on the
/// shelf, an expense, a staff take, and a film billed as its own activity. The figures are read as a change from a
/// baseline, because the scratch database is shared with the other scenarios.
/// </summary>
public sealed class ProfitActivityLinesSqlServerTests : IAsyncLifetime
{
    public Task InitializeAsync() => ScratchDb.EnterAsync();
    public Task DisposeAsync() => ScratchDb.LeaveAsync();

    private static readonly DateTimeOffset From = DateTimeOffset.UtcNow.AddDays(-1);
    private static readonly DateTimeOffset To = DateTimeOffset.UtcNow.AddDays(2);

    private static async Task<ProfitReport> ReportAsync()
    {
        await using var db = ScratchDb.NewContext();
        return await new ReportQueries(db).GetProfitAsync(From, To);
    }

    private static decimal Revenue(ProfitReport report, string key)
        => report.ActivityLines!.Where(l => l.Key == key).Sum(l => l.Revenue);

    private static decimal Cost(ProfitReport report, string key)
        => report.ActivityLines!.Where(l => l.Key == key).Sum(l => l.Cost);

    private static async Task<Guid> SeedProductAsync(Guid admin, string category, decimal price, decimal cost, decimal stock)
    {
        await using var db = ScratchDb.NewContext();
        var product = Product.CreateActive("P_" + Guid.NewGuid().ToString("N")[..8], null, null, category, "pcs", price, admin);
        product.ApplyMovement(StockMovementType.Purchase, stock, admin, "scratch seed", unitCost: cost);
        db.Products.Add(product);
        await db.SaveChangesAsync();
        return product.Id;
    }

    /// <summary>A film room that bills 100 EGP an hour, with one hour of film already played on the open shift.</summary>
    private static async Task<Guid> StartFilmSessionAsync(Guid shiftId)
    {
        Guid deviceId;
        await using (var db = ScratchDb.NewContext())
        {
            var device = new Device("FilmRoom_" + Guid.NewGuid().ToString("N")[..6], "Movie");
            device.SetRate(PlayType.Movie, 100m);
            db.Devices.Add(device);
            await db.SaveChangesAsync();
            deviceId = device.Id;
        }

        Guid sessionId;
        await using (var db = ScratchDb.NewContext())
        {
            var started = await new StartSessionHandler(new SessionRepository(db), new UnitOfWork(db))
                .HandleAsync(new StartSessionCommand(shiftId, deviceId, PlayType.Movie));
            Assert.True(started.IsSuccess, started.Error);
            sessionId = started.Value;
        }

        // The film started an hour ago, so the ticket is a figure the test can name instead of a few milliseconds of billing.
        await using (var db = ScratchDb.NewContext())
        {
            var session = await db.Sessions.Include(s => s.Segments).SingleAsync(s => s.Id == sessionId);
            var segment = session.Segments.OrderBy(s => s.StartedAt).First();
            typeof(SessionSegment).GetProperty(nameof(SessionSegment.StartedAt))!
                .SetValue(segment, DateTimeOffset.UtcNow.AddHours(-1));
            await db.SaveChangesAsync();
        }

        await using (var db = ScratchDb.NewContext())
        {
            var completed = await new SessionLifecycleHandler(new SessionRepository(db), new UnitOfWork(db))
                .CompleteAsync(sessionId, shiftId);
            Assert.True(completed.IsSuccess, completed.Error);
        }
        return sessionId;
    }

    [ScratchFact]
    public async Task A_day_with_a_discount_a_refund_an_expense_and_a_staff_take_reconciles_to_the_piaster()
    {
        var (admin, staff, shiftId) = await ScratchDb.SeedOpenShiftAsync(1_000m);

        // Known data: a cola at 20 costing 10, a bag of chips at 15 costing 5.
        var cola = await SeedProductAsync(admin, "مشروبات غازية", 20m, 10m, stock: 50m);
        var chips = await SeedProductAsync(admin, "سناكس أخرى", 15m, 5m, stock: 50m);

        var before = await ReportAsync();
        var filmSessionId = await StartFilmSessionAsync(shiftId);

        // Invoice 1: 3 colas + 2 chips + the film, with a 10 EGP discount.
        // The discount is an Admin's to give, so the Admin is the one checking this invoice out.
        var first = await ScratchDb.CheckoutWithRetryAsync(new CheckoutCommand(
            shiftId, admin, true,
            new[] { new SaleLineInput(cola, 3m), new SaleLineInput(chips, 2m) },
            filmSessionId,
            new DiscountRequest(DiscountType.Fixed, 10m, "عميل دائم"),
            "lines-1-" + Guid.NewGuid()));
        Assert.True(first.IsSuccess, first.Error);
        var filmTicket = first.Value!.Items.Single(i => i.ItemType == nameof(SaleItemType.Gaming)).LineTotal;

        // Invoice 2: one cola, refunded afterwards with the goods back on the shelf.
        var second = await ScratchDb.CheckoutWithRetryAsync(new CheckoutCommand(
            shiftId, staff, false, new[] { new SaleLineInput(cola, 1m) }, null, null, "lines-2-" + Guid.NewGuid()));
        Assert.True(second.IsSuccess, second.Error);

        var (refunds, refundDb) = ScratchDb.NewSaleHandler();
        await using (refundDb)
        {
            var refunded = await refunds.RefundAsync(second.Value!.Id, admin, "الزبون غيّر رأيه", returnToStock: true, shiftId, actorIsAdmin: true);
            Assert.True(refunded.IsSuccess, refunded.Error);
        }

        // A drawer expense, and one cola taken by a staff member at the staff price.
        await using (var db = ScratchDb.NewContext())
        {
            var expense = await new ExpensesHandler(new MoneyLedgerRepository(db), new ShiftRepository(db), new UnitOfWork(db), new AuditTrail(db), new AdminPayableStore(db), writeTransaction: new SqlWriteTransaction(db))
                .RecordAsync(new RecordExpenseEntryCommand(admin, "مستلزمات", 40m, DateTimeOffset.UtcNow, MoneySource.Drawer, null, "ci", "lines-exp-" + Guid.NewGuid()));
            Assert.True(expense.IsSuccess, expense.Error);
        }
        await using (var db = ScratchDb.NewContext())
        {
            var taken = await new StaffConsumptionHandler(new ProductRepository(db), new MoneyLedgerRepository(db), new ShiftRepository(db), new UnitOfWork(db), StockGates.For(db))
                .RecordAsync(new RecordConsumptionCommand(admin, staff, cola, 1m, DateTimeOffset.UtcNow, null));
            Assert.True(taken.IsSuccess, taken.Error);
        }

        var after = await ReportAsync();
        var statement = after.Statement;

        // What each line moved by, to the piaster.
        Assert.Equal(filmTicket, Revenue(after, ProfitActivityLines.Films) - Revenue(before, ProfitActivityLines.Films));
        Assert.Equal(0m, Revenue(after, ProfitActivityLines.Play) - Revenue(before, ProfitActivityLines.Play));
        // Drinks: the 3 colas on the first invoice and the cola on the refunded one (a refunded invoice keeps its lines,
        // and the statement's refund row takes the money back once). The staff member's cola is its own line, not here.
        Assert.Equal(80m, Revenue(after, ProfitActivityLines.Drinks) - Revenue(before, ProfitActivityLines.Drinks));
        Assert.Equal(40m, Cost(after, ProfitActivityLines.Drinks) - Cost(before, ProfitActivityLines.Drinks));
        // Products: the two bags of chips.
        Assert.Equal(30m, Revenue(after, ProfitActivityLines.Products) - Revenue(before, ProfitActivityLines.Products));
        Assert.Equal(10m, Cost(after, ProfitActivityLines.Products) - Cost(before, ProfitActivityLines.Products));
        // Staff consumption at the staff price (20) with what it cost the shop (10).
        Assert.Equal(20m, Revenue(after, ProfitActivityLines.Staff) - Revenue(before, ProfitActivityLines.Staff));
        Assert.Equal(10m, Cost(after, ProfitActivityLines.Staff) - Cost(before, ProfitActivityLines.Staff));

        // The rows the page settles them with, and the profit they have to reach.
        Assert.Equal(10m, statement.Discounts - before.Statement.Discounts);
        Assert.Equal(20m, statement.Refunds - before.Statement.Refunds);
        Assert.Equal(10m, statement.ReturnedToStockCost - before.Statement.ReturnedToStockCost);
        Assert.Equal(40m, statement.OperatingExpenses - before.Statement.OperatingExpenses);
        // The ticket is the only figure that is not a round number (it is an hour of billing, rounded up to whole EGP),
        // so the profit the day adds is read off it rather than assumed: 80 + 30 + 20 + ticket - 60 - 10 - 20 + 10.
        Assert.Equal(50m + filmTicket, statement.GrossProfit - before.Statement.GrossProfit);
        Assert.Equal(10m + filmTicket, statement.NetProfit - before.Statement.NetProfit);

        // And the arithmetic itself, on the whole period and not only on the change: every line the page prints, settled
        // into the statement the server printed under it.
        var lines = after.ActivityLines!;
        var revenue = lines.Sum(l => l.Revenue);
        var cost = lines.Sum(l => l.Cost);
        Assert.Equal(statement.GrossProfit, revenue - cost - statement.Discounts - statement.Refunds + statement.ReturnedToStockCost);
        Assert.Equal(statement.NetProfit, statement.GrossProfit - statement.OperatingExpenses);
        Assert.Equal(statement.GamingRevenue, Revenue(after, ProfitActivityLines.Play) + Revenue(after, ProfitActivityLines.Films));
        Assert.Equal(statement.ProductRevenue, Revenue(after, ProfitActivityLines.Drinks) + Revenue(after, ProfitActivityLines.Products));
        Assert.Equal(statement.StaffRevenue, Revenue(after, ProfitActivityLines.Staff));
        Assert.Equal(statement.ProductCost, cost);
    }
}
