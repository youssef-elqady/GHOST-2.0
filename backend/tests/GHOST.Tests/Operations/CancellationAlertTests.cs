using GHOST.Application.Alerts;
using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace GHOST.Tests.Operations;

/// <summary>Repeated cancellations: counted per shift, alerted at the threshold, attributed to that shift's staff.</summary>
public sealed class CancellationAlertTests
{
    private static readonly AlertThresholds Thresholds = new(500, 50, 20, 3, 200);

    private static void Cancel(GHOSTDbContext db, Shift shift, int count)
    {
        for (var i = 0; i < count; i++)
        {
            var s = new Session(shift.Id, Guid.NewGuid(), PlayType.Single, 60m);
            s.CancelSession(shift.Id, "test");
            db.Sessions.Add(s);
        }
    }

    [Fact]
    public async Task OnlyShiftsAtOrAboveTheThreshold_AreAlerted_WithTheRightSeverity()
    {
        var staffA = Guid.NewGuid();
        var staffC = Guid.NewGuid();
        var staffB = Guid.NewGuid();
        var day = new BusinessDay(new DateOnly(2026, 11, 29));
        var few = day.OpenShift(staffA, 100m);
        var edge = day.OpenShift(staffB, 100m);
        var many = day.OpenShift(staffC, 100m);

        await using var db = new GHOSTDbContext(new DbContextOptionsBuilder<GHOSTDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString("N")).Options);
        db.Shifts.AddRange(few, edge, many);
        Cancel(db, few, 2);   // below 3: no alert
        Cancel(db, edge, 3);  // exactly 3: Warning
        Cancel(db, many, 9);  // 3x the threshold: Critical
        await db.SaveChangesAsync();

        var alerts = (await new AlertQueries(db).GetAlertsAsync(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1), Thresholds))
            .Where(a => a.Type == AlertTypes.RepeatedCancellations).ToList();

        Assert.Equal(2, alerts.Count);
        Assert.DoesNotContain(alerts, a => a.EntityId == few.Id);
        var e = alerts.Single(a => a.EntityId == edge.Id);
        Assert.Equal("Warning", e.Severity);
        Assert.Equal(staffB, e.StaffUserId);
        Assert.Equal("Critical", alerts.Single(a => a.EntityId == many.Id).Severity);
    }
}
