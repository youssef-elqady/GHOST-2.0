using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace GHOST.Tests.Reports;

public sealed class DeviceUsageTests
{
    [Fact]
    public async Task DeviceUsage_AccumulatesSessionsInsteadOfReturningZeros()
    {
        await using var db = new GHOSTDbContext(new DbContextOptionsBuilder<GHOSTDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString("N")).Options);
        var device = new Device("PS5", "PlayStation");
        var unused = new Device("PS4", "PlayStation");
        var first = new Session(Guid.NewGuid(), device.Id, PlayType.Single, 60m);
        var second = new Session(Guid.NewGuid(), device.Id, PlayType.Single, 60m);
        foreach (var session in new[] { first, second })
        {
            var end = DateTimeOffset.UtcNow.AddMinutes(-5);
            typeof(SessionSegment).GetProperty(nameof(SessionSegment.StartedAt))!.SetValue(session.Segments.Single(), end.AddMinutes(-15));
            session.MarkPowerOutage(end, end.AddMinutes(5));
            session.CloseAfterOutage(session.StartShiftId);
        }
        db.Devices.AddRange(device, unused);
        db.Sessions.AddRange(first, second);
        await db.SaveChangesAsync();
        var rows = await new ReportQueries(db).GetDeviceReportAsync(first.CreatedAt.AddDays(-1), second.CreatedAt.AddDays(1));
        var used = Assert.Single(rows.Where(x => x.DeviceId == device.Id));
        Assert.Equal(2, used.Sessions);
        Assert.Equal(0.50m, used.Hours);
        Assert.Equal(30m, used.Revenue);
        var empty = Assert.Single(rows.Where(x => x.DeviceId == unused.Id));
        Assert.Equal(0m, empty.Hours);
        Assert.Equal(0, empty.Sessions);
    }
}
