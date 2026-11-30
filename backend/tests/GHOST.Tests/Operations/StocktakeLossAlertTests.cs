using GHOST.Application.Alerts;
using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace GHOST.Tests.Operations;

/// <summary>Stocktake loss alert: approved counts below system stock, valued at average cost, alerted at the threshold.</summary>
public sealed class StocktakeLossAlertTests
{
    private static readonly AlertThresholds Thresholds = new(500, 50, 20, 3, 200);
    private static readonly Guid Admin = Guid.NewGuid();

    private static (Stocktake, Product) Approved(decimal counted)
    {
        var p = Product.CreateActive("كولا " + Guid.NewGuid().ToString("N")[..4], null, null, "مشروبات", "علبة", 25m, Admin);
        p.ApplyMovement(StockMovementType.Purchase, 100m, Admin, "رصيد", unitCost: 10m); // 100 units at cost 10
        var st = Stocktake.Start(Admin, new[] { p });
        st.RecordCounts(new Dictionary<Guid, decimal> { [p.Id] = counted });
        st.Submit();
        st.Approve(Admin, null, new Dictionary<Guid, Product> { [p.Id] = p });
        return (st, p);
    }

    [Fact]
    public async Task OnlyLossesAtOrAboveTheThreshold_AreAlerted_ValuedAtAverageCost()
    {
        var (small, ps) = Approved(90m);   // loss 10 x 10 = 100: no alert
        var (edge, pe) = Approved(80m);    // loss 20 x 10 = 200: Warning
        var (huge, ph) = Approved(30m);    // loss 70 x 10 = 700: Critical (>= 3 x 200)
        var (gain, pg) = Approved(120m);   // surplus: never a loss alert

        await using var db = new GHOSTDbContext(new DbContextOptionsBuilder<GHOSTDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString("N")).Options);
        db.Products.AddRange(ps, pe, ph, pg);
        db.Stocktakes.AddRange(small, edge, huge, gain);
        await db.SaveChangesAsync();

        var alerts = (await new AlertQueries(db).GetAlertsAsync(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1), Thresholds))
            .Where(a => a.Type == AlertTypes.StocktakeLoss).ToList();

        Assert.Equal(2, alerts.Count);
        var e = alerts.Single(a => a.EntityId == edge.Id);
        Assert.Equal("Warning", e.Severity);
        Assert.Equal(200m, e.Amount);
        var h = alerts.Single(a => a.EntityId == huge.Id);
        Assert.Equal("Critical", h.Severity);
        Assert.Equal(700m, h.Amount);
    }
}
