using GHOST.Application.Reports;
using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace GHOST.Tests.Reports;

/// <summary>
/// The profit statement on a period that actually carried a discount. The invoice total is after the discount while
/// the two item lines are before it, so unless the discount is its own row the column cannot be read: the item lines
/// add up to more than the invoice total above them by exactly the discount.
/// The fixture is the venue's own shape - play time 40, products 820, discount 20, invoice total 840.
/// </summary>
public sealed class ProfitStatementDiscountTests
{
    [Fact]
    public async Task The_discount_is_its_own_row_and_the_item_lines_are_the_pre_discount_amounts()
    {
        var admin = Guid.NewGuid();
        var staff = Guid.NewGuid();
        var shift = new BusinessDay(new DateOnly(2026, 12, 4)).OpenShift(staff, 100m);

        // One hour of play at 40/h bills exactly 40.
        var session = new Session(shift.Id, Guid.NewGuid(), PlayType.Single, 40m);
        var now = DateTimeOffset.UtcNow;
        SetSegment(session.Segments.OrderBy(s => s.StartedAt).Single(), now.AddMinutes(-60), now);
        session.CompleteSession(shift.Id);

        // 10 x 82 = 820 of products.
        var product = Product.CreateActive("سناكس", null, null, "سناكس", "قطعة", 82m, admin);
        product.ApplyMovement(StockMovementType.Purchase, 10m, admin, "رصيد", unitCost: 40m);

        var sale = Sale.CheckoutCash(
            shift, staff, "GS-2026-92001",
            new[] { new Sale.ProductLine(product, 10m) },
            new Sale.GamingLine(session, "جلسة"),
            new Sale.DiscountInput(DiscountType.Fixed, 20m, "عميل دائم", admin),
            "k-discount-1");

        await using var db = new GHOSTDbContext(new DbContextOptionsBuilder<GHOSTDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString("N")).Options);
        db.Shifts.Add(shift);
        db.Sessions.Add(session);
        db.Products.Add(product);
        db.Sales.Add(sale);
        await db.SaveChangesAsync();

        var statement = (await new ReportQueries(db)
            .GetProfitAsync(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1))).Statement;

        // What the two item rows read: before the discount.
        Assert.Equal(40m, statement.GamingRevenue);
        Assert.Equal(820m, statement.ProductRevenue);
        // What the header row reads: after it.
        Assert.Equal(840m, statement.InvoicesRevenue);
        Assert.Equal(840m, statement.GrossRevenue);
        // And the row that explains the difference.
        Assert.Equal(20m, statement.Discounts);
        Assert.Equal(0m, statement.Refunds);
        Assert.Equal(840m, statement.NetRevenue);

        // The column adds up: the item lines minus the discount are the invoice total.
        Assert.Equal(statement.GrossRevenue, statement.GamingRevenue + statement.ProductRevenue - statement.Discounts);
        // The sub-line under صافي الإيراد is invoice total (plus staff) minus refunds.
        Assert.Equal(statement.NetRevenue, statement.InvoicesRevenue + statement.StaffRevenue - statement.Refunds);
        // The formula the statement used to print was wrong by exactly the discount, never by anything else.
        Assert.Equal(statement.Discounts,
            statement.GamingRevenue + statement.ProductRevenue - statement.Refunds - statement.NetRevenue);
    }

    private static void SetSegment(SessionSegment segment, DateTimeOffset start, DateTimeOffset end)
    {
        typeof(SessionSegment).GetProperty(nameof(SessionSegment.StartedAt))!.SetValue(segment, start);
        typeof(SessionSegment).GetProperty(nameof(SessionSegment.EndedAt))!.SetValue(segment, end);
    }
}
