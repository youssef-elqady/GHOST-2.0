using GHOST.Application.Alerts;
using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace GHOST.Tests.Cash;

/// <summary>A running session paused for more than the allowed minutes raises an alert, and only while it is still paused.</summary>
public sealed class PausedSessionAlertTests
{
    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private static GHOSTDbContext NewDb()
        => new(new DbContextOptionsBuilder<GHOSTDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString("N")).Options);

    private static async Task<List<AlertDto>> PausedAlertsAsync(GHOSTDbContext db, DateTimeOffset now, int minutes)
        => (await new AlertQueries(db, new FixedTime(now)).GetAlertsAsync(now.AddDays(-1), now.AddDays(1), new AlertThresholds(500, 50, 20, 3, 200, minutes)))
            .Where(a => a.Type == AlertTypes.PausedSessionTooLong).ToList();

    [Fact]
    public async Task PausedLongerThanTheLimit_Alerts_WithDeviceAndMinutes_AndSeverityFollowsTheSetting()
    {
        var device = new Device("PS1", "PlayStation");
        var session = new Session(Guid.NewGuid(), device.Id, PlayType.Single, 60m);
        session.PauseActiveDevice();
        await using var db = NewDb();
        db.Devices.Add(device);
        db.Sessions.Add(session);
        await db.SaveChangesAsync();
        var pausedAt = session.Segments.Single().Pauses.Single().StartedAt;

        // 4 minutes: no alert yet
        Assert.Empty(await PausedAlertsAsync(db, pausedAt.AddMinutes(4), 5));

        // 6 minutes: alert, Warning, naming the device and the minutes
        var alert = Assert.Single(await PausedAlertsAsync(db, pausedAt.AddMinutes(6), 5));
        Assert.Equal(session.Id, alert.EntityId);
        Assert.Equal("PS1", alert.Detail);
        Assert.Equal(6m, alert.Amount);
        Assert.Equal("Warning", alert.Severity);

        // 16 minutes (more than 3x the limit): Critical
        Assert.Equal("Critical", Assert.Single(await PausedAlertsAsync(db, pausedAt.AddMinutes(16), 5)).Severity);

        // The setting is honored: a 30 minute limit means no alert at 16 minutes
        Assert.Empty(await PausedAlertsAsync(db, pausedAt.AddMinutes(16), 30));
    }

    [Fact]
    public async Task ResumedSession_NoLongerAlerts()
    {
        var device = new Device("PS2", "PlayStation");
        var session = new Session(Guid.NewGuid(), device.Id, PlayType.Single, 60m);
        session.PauseActiveDevice();
        var pausedAt = session.Segments.Single().Pauses.Single().StartedAt;
        session.ResumeActiveDevice();
        await using var db = NewDb();
        db.Devices.Add(device);
        db.Sessions.Add(session);
        await db.SaveChangesAsync();

        Assert.Empty(await PausedAlertsAsync(db, pausedAt.AddMinutes(60), 5));
    }

    [Fact]
    public async Task SessionWaitingAfterPowerCut_AlertNamesTheDevice_AndIsListedAsNeedingReview()
    {
        var device = new Device("PS5", "PlayStation");
        var session = new Session(Guid.NewGuid(), device.Id, PlayType.Single, 60m);
        var recovered = DateTimeOffset.UtcNow;
        session.MarkPowerOutage(recovered.AddMinutes(-30), recovered);
        await using var db = NewDb();
        db.Devices.Add(device);
        db.Sessions.Add(session);
        await db.SaveChangesAsync();

        var alerts = await new AlertQueries(db, new FixedTime(recovered)).GetAlertsAsync(recovered.AddDays(-1), recovered.AddDays(1), new AlertThresholds(500, 50, 20, 3, 200, 5));
        var alert = Assert.Single(alerts, a => a.Type == AlertTypes.OutageReviewPending);
        Assert.Equal(session.Id, alert.EntityId);
        Assert.Equal("PS5", alert.Detail);
    }
}
