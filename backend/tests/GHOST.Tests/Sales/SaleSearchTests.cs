using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Infrastructure.Persistence;
using GHOST.Infrastructure.Persistence.Repositories;
using Microsoft.EntityFrameworkCore;

namespace GHOST.Tests.Sales;

/// <summary>The paged invoice list can be narrowed by invoice number and by creation time, and the total follows the filter.</summary>
public sealed class SaleSearchTests
{
    private static readonly Guid Admin = Guid.NewGuid();

    private static Sale Make(Shift shift, Guid staff, string number)
    {
        var p = Product.CreateActive("كولا", null, null, "مشروبات", "علبة", 100m, Admin);
        p.ApplyMovement(StockMovementType.Purchase, 5m, Admin, "رصيد", unitCost: 1m);
        return Sale.CheckoutCash(shift, staff, number, new[] { new Sale.ProductLine(p, 1m) }, null, null, "k" + Guid.NewGuid());
    }

    [Fact]
    public async Task SearchAndTimeRange_FilterTheRowsAndTheTotal()
    {
        var staff = Guid.NewGuid();
        var shift = new BusinessDay(new DateOnly(2026, 11, 29)).OpenShift(staff, 100m);
        var a = Make(shift, staff, "GS-2026-00001");
        var b = Make(shift, staff, "GS-2026-00002");
        var c = Make(shift, staff, "GS-2026-00017");

        await using var db = new GHOSTDbContext(new DbContextOptionsBuilder<GHOSTDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString("N")).Options);
        db.Shifts.Add(shift);
        db.Sales.AddRange(a, b, c);
        await db.SaveChangesAsync();
        var repo = new SaleRepository(db);

        var all = await repo.ListPageAsync(null, null, null, 0, 50);
        Assert.Equal(3, all.Total);

        var one = await repo.ListPageAsync(null, null, null, 0, 50, search: "00017");
        Assert.Equal(1, one.Total);
        Assert.Equal(c.Id, one.Items.Single().Id);

        var padded = await repo.ListPageAsync(null, null, null, 0, 50, search: "  GS-2026-000  ");
        Assert.Equal(3, padded.Total);

        var future = await repo.ListPageAsync(null, null, null, 0, 50, from: DateTimeOffset.UtcNow.AddDays(1));
        Assert.Equal(0, future.Total);
        Assert.Empty(future.Items);

        var window = await repo.ListPageAsync(null, null, null, 0, 50, from: DateTimeOffset.UtcNow.AddDays(-1), to: DateTimeOffset.UtcNow.AddDays(1));
        Assert.Equal(3, window.Total);

        var miss = await repo.ListPageAsync(null, null, null, 0, 50, search: "ZZZ");
        Assert.Equal(0, miss.Total);
    }

    [Fact]
    public void ToDto_ReportsTheRefundedAmount_OnlyForRefundedInvoices()
    {
        var staff = Guid.NewGuid();
        var shift = new BusinessDay(new DateOnly(2026, 11, 29)).OpenShift(staff, 500m);
        var paid = Make(shift, staff, "GS-2026-00031");
        var refunded = Make(shift, staff, "GS-2026-00032");
        refunded.RefundAll(Admin, "طلب العميل", false, shift, new Dictionary<Guid, Product>());

        Assert.Equal(0m, GHOST.Application.Sales.SaleHandler.ToDto(paid).RefundedAmount);
        Assert.Equal(refunded.PaidTotal, GHOST.Application.Sales.SaleHandler.ToDto(refunded).RefundedAmount);
        Assert.True(refunded.PaidTotal > 0);
    }
}
