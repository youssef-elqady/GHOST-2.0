using GHOST.Application.Alerts;
using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace GHOST.Tests.Cash;

/// <summary>The Admin is alerted to every closed shift that is short. The threshold only sets how urgent it is.</summary>
public sealed class ShiftShortageAlertTests
{
    private static readonly AlertThresholds Thresholds = new(500, 50, 20, 3, 200);

    [Fact]
    public async Task SmallShortage_BelowTheThreshold_StillAlertsAdmin_AsWarning_AndLargeOneIsCritical()
    {
        var staff = Guid.NewGuid();
        Shift Closed(decimal counted, string? reason)
        {
            var s = new BusinessDay(new DateOnly(2026, 11, 29)).OpenShift(staff, 250m);
            s.Close(counted, reason);
            return s;
        }
        var small = Closed(230m, "عجز");     // -20, below the 50 threshold
        var large = Closed(90m, "عجز كبير"); // -160, above 3x the threshold
        var surplus = Closed(260m, null);
        var exact = Closed(250m, null);

        await using var db = new GHOSTDbContext(new DbContextOptionsBuilder<GHOSTDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString("N")).Options);
        db.Shifts.AddRange(small, large, surplus, exact);
        await db.SaveChangesAsync();

        var alerts = (await new AlertQueries(db).GetAlertsAsync(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1), Thresholds))
            .Where(a => a.Type == AlertTypes.CashShortage).ToList();

        Assert.Equal(2, alerts.Count);
        Assert.Equal("Warning", alerts.Single(a => a.EntityId == small.Id).Severity);
        Assert.Equal(20m, alerts.Single(a => a.EntityId == small.Id).Amount);
        Assert.Equal("Critical", alerts.Single(a => a.EntityId == large.Id).Severity);
    }

    [Theory]
    [InlineData(5, "Critical")]    // shortage 20 >= 3 x 5
    [InlineData(50, "Warning")]    // 20 < 3 x 50
    [InlineData(500, "Warning")]   // raising the setting never hides the alert, it only lowers the urgency
    public async Task TheSetting_ChangesOnlyTheSeverity_NeverWhetherTheAlertAppears(int threshold, string expected)
    {
        var s = new BusinessDay(new DateOnly(2026, 11, 29)).OpenShift(Guid.NewGuid(), 250m);
        s.Close(230m, "عجز");

        await using var db = new GHOSTDbContext(new DbContextOptionsBuilder<GHOSTDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString("N")).Options);
        db.Shifts.Add(s);
        await db.SaveChangesAsync();

        var t = new AlertThresholds(500, threshold, 20, 3, 200);
        var alert = Assert.Single((await new AlertQueries(db).GetAlertsAsync(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1), t))
            .Where(a => a.Type == AlertTypes.CashShortage));
        Assert.Equal(expected, alert.Severity);
    }
}
