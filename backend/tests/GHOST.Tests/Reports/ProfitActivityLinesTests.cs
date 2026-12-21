using GHOST.Application.Reports;
using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace GHOST.Tests.Reports;

/// <summary>
/// The profit page prints one line per activity - play time, films, drinks, products, staff consumption - and then the
/// statement's own gross and net profit under them. Those lines come from the server now (the page no longer adds two
/// reports together), so the one thing that has to hold is arithmetic: the lines settle into the statement to the
/// piaster, on a period that carries a discount, a movie ticket and staff consumption at the same time.
/// </summary>
public sealed class ProfitActivityLinesTests
{
    private static readonly Guid Admin = Guid.NewGuid();
    private static readonly Guid Staff = Guid.NewGuid();

    private static void SetSegment(SessionSegment segment, DateTimeOffset start, DateTimeOffset end)
    {
        typeof(SessionSegment).GetProperty(nameof(SessionSegment.StartedAt))!.SetValue(segment, start);
        typeof(SessionSegment).GetProperty(nameof(SessionSegment.EndedAt))!.SetValue(segment, end);
    }

    private static (GHOSTDbContext Db, Session Movie, Session Single, Product Cola, Product Chips) World()
    {
        var db = new GHOSTDbContext(new DbContextOptionsBuilder<GHOSTDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString("N")).Options);
        var shift = new BusinessDay(new DateOnly(2026, 12, 20)).OpenShift(Staff, 500m);
        db.Shifts.Add(shift);

        var now = DateTimeOffset.UtcNow;

        // One hour of a film at 60/h bills exactly 60; one hour of single play at 40/h bills exactly 40.
        var movie = new Session(shift.Id, Guid.NewGuid(), PlayType.Movie, 60m);
        SetSegment(movie.Segments.OrderBy(s => s.StartedAt).Single(), now.AddMinutes(-60), now);
        movie.CompleteSession(shift.Id);
        var single = new Session(shift.Id, Guid.NewGuid(), PlayType.Single, 40m);
        SetSegment(single.Segments.OrderBy(s => s.StartedAt).Single(), now.AddMinutes(-60), now);
        single.CompleteSession(shift.Id);
        db.Sessions.AddRange(movie, single);

        var cola = Product.CreateActive("كولا", null, null, "مشروبات غازية", "علبة", 20m, Admin);
        cola.ApplyMovement(StockMovementType.Purchase, 20m, Admin, "بداية", unitCost: 10m);
        var chips = Product.CreateActive("شيبسي", null, null, "سناكس أخرى", "كيس", 15m, Admin);
        chips.ApplyMovement(StockMovementType.Purchase, 20m, Admin, "بداية", unitCost: 5m);
        db.Products.AddRange(cola, chips);

        // The film's invoice carries a 10 EGP discount: 3 colas (60) + 2 chips (30) + the film (60) = 150, billed at 140.
        db.Sales.Add(Sale.CheckoutCash(
            shift, Staff, "GS-2026-31001",
            new[] { new Sale.ProductLine(cola, 3m), new Sale.ProductLine(chips, 2m) },
            new Sale.GamingLine(movie, "فيلم"),
            new Sale.DiscountInput(DiscountType.Fixed, 10m, "عميل دائم", Admin),
            "k-lines-1"));

        // The single-play session on its own invoice.
        db.Sales.Add(Sale.CheckoutCash(
            shift, Staff, "GS-2026-31002",
            Array.Empty<Sale.ProductLine>(),
            new Sale.GamingLine(single, "جلسة"),
            null,
            "k-lines-2"));

        // One cola taken by a staff member at the staff price: a sale on its own line, never folded into the drinks line.
        db.StaffConsumptions.Add(StaffConsumption.Record(Staff, cola.Id, 1m, 20m, 10m, now, Admin, shift.Id, "اختبار"));

        db.SaveChanges();
        return (db, movie, single, cola, chips);
    }

    [Fact]
    public async Task The_lines_settle_into_the_statement_to_the_piaster()
    {
        var (db, _, _, _, _) = World();
        await using var _db = db;

        var report = await new ReportQueries(db).GetProfitAsync(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        var statement = report.Statement;
        var lines = report.ActivityLines;

        Assert.NotNull(lines);
        var revenue = lines!.Sum(l => l.Revenue);
        var cost = lines.Sum(l => l.Cost);

        // What the page prints, from the server's own lines, reaches the statement's gross and net profit exactly.
        Assert.Equal(statement.GrossProfit, revenue - cost - statement.Discounts - statement.Refunds + statement.ReturnedToStockCost);
        Assert.Equal(statement.NetProfit, statement.GrossProfit - statement.OperatingExpenses);

        // And every line is the statement's own figure for that activity, not a second calculation of it.
        var play = lines.Where(l => l.Key is ProfitActivityLines.Play or ProfitActivityLines.Films).Sum(l => l.Revenue);
        Assert.Equal(statement.GamingRevenue, play);
        Assert.Equal(statement.ProductRevenue, lines.Where(l => l.Key is ProfitActivityLines.Drinks or ProfitActivityLines.Products).Sum(l => l.Revenue));
        Assert.Equal(statement.StaffRevenue, lines.Where(l => l.Key == ProfitActivityLines.Staff).Sum(l => l.Revenue));
        Assert.Equal(statement.ProductCost, cost);

        // The statement carries a discount, so the item lines (before it) are above the invoice totals by exactly that.
        Assert.Equal(10m, statement.Discounts);
        Assert.Equal(180m, statement.GrossRevenue);
    }

    [Fact]
    public async Task A_film_is_its_own_line_and_play_time_is_not_it()
    {
        var (db, _, _, _, _) = World();
        await using var _db = db;

        var lines = (await new ReportQueries(db).GetProfitAsync(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1))).ActivityLines!;
        var play = lines.Single(l => l.Key == ProfitActivityLines.Play);
        var films = lines.Single(l => l.Key == ProfitActivityLines.Films);

        Assert.Equal(40m, play.Revenue);
        Assert.Equal(60m, films.Revenue);
        // A film is a ticket, not play time: it carries no cost of goods, and its profit is its revenue.
        Assert.Equal(0m, films.Cost);
        Assert.Equal(60m, films.Profit);
    }

    [Fact]
    public async Task Drinks_and_products_are_split_by_the_category_and_staff_is_its_own_line()
    {
        var (db, _, _, _, _) = World();
        await using var _db = db;

        var lines = (await new ReportQueries(db).GetProfitAsync(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1))).ActivityLines!;

        var drinks = lines.Single(l => l.Key == ProfitActivityLines.Drinks);
        var products = lines.Single(l => l.Key == ProfitActivityLines.Products);
        var staff = lines.Single(l => l.Key == ProfitActivityLines.Staff);

        // 3 colas sold on the film's invoice. The cola the staff member took is NOT here: it is the staff line.
        Assert.Equal(60m, drinks.Revenue);
        Assert.Equal(30m, drinks.Cost);
        // 2 bags of chips.
        Assert.Equal(30m, products.Revenue);
        Assert.Equal(10m, products.Cost);
        // 1 cola at the staff price, with what it cost the shop.
        Assert.Equal(20m, staff.Revenue);
        Assert.Equal(10m, staff.Cost);
    }

    [Fact]
    public async Task A_period_with_nothing_in_it_prints_no_lines()
    {
        var (db, _, _, _, _) = World();
        await using var _db = db;

        var report = await new ReportQueries(db).GetProfitAsync(DateTimeOffset.UtcNow.AddYears(2), DateTimeOffset.UtcNow.AddYears(2).AddDays(1));
        Assert.Empty(report.ActivityLines!);
        Assert.Equal(0m, report.Statement.NetProfit);
    }
}
