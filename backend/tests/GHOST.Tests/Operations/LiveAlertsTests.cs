using GHOST.Application.Alerts;
using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace GHOST.Tests.Operations;

/// <summary>
/// Owner, 6 Dec 2026: the Admin sees every warning in the bell. Three live alerts, computed from current data, one line each, no
/// duplicates, gone by themselves when the cause is gone. EF in-memory (logic only, not SQL Server translation).
/// </summary>
public sealed class LiveAlertsTests
{
    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private static GHOSTDbContext NewDb()
        => new(new DbContextOptionsBuilder<GHOSTDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString("N")).Options);

    private static async Task<List<AlertDto>> AlertsAsync(GHOSTDbContext db, DateTimeOffset now)
        => (await new AlertQueries(db, new FixedTime(now)).GetAlertsAsync(now.AddDays(-1), now.AddDays(1), new AlertThresholds(500, 50, 20, 3, 200, 5))).ToList();

    private static Product Tracked(string name, decimal stock, Guid by)
    {
        var p = Product.CreateActive(name, null, null, "مشروبات", "كانز", 15m, by, trackStock: true);
        if (stock > 0) p.ApplyMovement(StockMovementType.Purchase, stock, by, "opening", unitCost: 5m);
        return p;
    }

    [Fact]
    public async Task Low_stock_is_one_alert_for_all_products_below_their_minimum_and_goes_when_restocked()
    {
        var by = Guid.NewGuid();
        await using var db = NewDb();
        var a = Tracked("سفن أب", 3, by);      // below the default minimum of 10
        var b = Tracked("شاي", 0, by);         // empty
        var ok = Tracked("مياه", 50, by);      // fine
        db.Products.AddRange(a, b, ok);
        await db.SaveChangesAsync();

        var alert = Assert.Single((await AlertsAsync(db, DateTimeOffset.UtcNow)).Where(x => x.Type == AlertTypes.LowStock));
        Assert.Equal(2m, alert.Amount);
        Assert.Contains("سفن أب", alert.Detail);
        Assert.DoesNotContain("مياه", alert.Detail);

        a.ApplyMovement(StockMovementType.Purchase, 20m, by, "restock", unitCost: 5m);
        b.ApplyMovement(StockMovementType.Purchase, 20m, by, "restock", unitCost: 5m);
        await db.SaveChangesAsync();
        Assert.Empty((await AlertsAsync(db, DateTimeOffset.UtcNow)).Where(x => x.Type == AlertTypes.LowStock));
    }

    [Fact]
    public async Task A_timed_session_past_its_time_alerts_with_device_and_minutes_over_and_an_untimed_one_does_not()
    {
        var device = new Device("PS1", "PlayStation");
        var timed = new Session(Guid.NewGuid(), device.Id, PlayType.Single, 60m, timeLimitMinutes: 30);
        var untimed = new Session(Guid.NewGuid(), new Device("PS2", "PlayStation").Id, PlayType.Single, 60m);
        await using var db = NewDb();
        db.Devices.Add(device);
        db.Sessions.AddRange(timed, untimed);
        await db.SaveChangesAsync();
        var start = timed.StartedAt;

        Assert.Empty((await AlertsAsync(db, start.AddMinutes(29))).Where(x => x.Type == AlertTypes.SessionOverTime));

        var alert = Assert.Single((await AlertsAsync(db, start.AddMinutes(41).AddSeconds(30))).Where(x => x.Type == AlertTypes.SessionOverTime));
        Assert.Equal(timed.Id, alert.EntityId);
        Assert.Equal("PS1", alert.Detail);
        Assert.Equal(11m, alert.Amount);
    }

    [Fact]
    public async Task Waiting_drinks_from_cancelled_sessions_are_one_alert_with_their_value_and_go_when_taken()
    {
        var by = Guid.NewGuid();
        await using var db = NewDb();
        var tea = Tracked("شاي", 20, by);
        var shift = new BusinessDay(new DateOnly(2026, 12, 6)).OpenShift(by, 0m);
        var cancelled = new Session(shift.Id, Guid.NewGuid(), PlayType.Single, 60m);
        cancelled.CancelSession(shift.Id, "test");
        var running = new Session(shift.Id, Guid.NewGuid(), PlayType.Single, 60m);
        var waiting = new SessionItem(cancelled.Id, tea.Id, 2m, by);
        db.Products.Add(tea);
        db.Sessions.AddRange(cancelled, running);
        db.SessionItems.AddRange(waiting, new SessionItem(running.Id, tea.Id, 5m, by)); // a drink on a running session is not waiting
        await db.SaveChangesAsync();

        var alert = Assert.Single((await AlertsAsync(db, DateTimeOffset.UtcNow)).Where(x => x.Type == AlertTypes.CancelledDrinksWaiting));
        Assert.Equal(30m, alert.Amount);      // 2 x 15
        Assert.Equal("2", alert.Detail);

        waiting.Remove(by);                   // charged, or taken as a debt at shift close
        await db.SaveChangesAsync();
        Assert.Empty((await AlertsAsync(db, DateTimeOffset.UtcNow)).Where(x => x.Type == AlertTypes.CancelledDrinksWaiting));
    }
}
