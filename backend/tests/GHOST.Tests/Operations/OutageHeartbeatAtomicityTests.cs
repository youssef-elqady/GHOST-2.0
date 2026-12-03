using GHOST.Application.Abstractions.Auditing;
using GHOST.Application.Abstractions.Persistence;
using GHOST.Application.Sessions;
using GHOST.Domain.Entities;
using GHOST.Domain.Enums;

namespace GHOST.Tests.Operations;

/// <summary>
/// Recovery closes sessions and moves the heartbeat. The two must land together: a stale heartbeat after a
/// successful close would make the next start treat a session started after the recovery as an outage casualty.
/// </summary>
public sealed class OutageHeartbeatAtomicityTests
{
    private sealed class Outages : IOutageRepository
    {
        public DateTimeOffset? Beat;
        public DateTimeOffset? PendingBeat;
        public int ImmediateSaves;
        public bool ImmediateSaveThrows;
        public List<Session> Active = new();
        public List<Guid> Released = new();

        public Task<DateTimeOffset?> GetHeartbeatAsync(CancellationToken cancellationToken = default) => Task.FromResult(Beat);

        public Task SaveHeartbeatAsync(DateTimeOffset now, CancellationToken cancellationToken = default)
        {
            ImmediateSaves++;
            if (ImmediateSaveThrows) throw new InvalidOperationException("heartbeat write failed");
            Beat = now;
            return Task.CompletedTask;
        }

        public void SetHeartbeat(DateTimeOffset now) => PendingBeat = now;

        public Task<IReadOnlyList<Session>> ListActiveSessionsAsync(CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<Session>>(Active);

        public Task<IReadOnlyList<Session>> ListNeedingReviewAsync(CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<Session>>([]);

        public Task<IReadOnlyDictionary<Guid, string>> GetDeviceNamesAsync(IReadOnlyCollection<Guid> deviceIds, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyDictionary<Guid, string>>(new Dictionary<Guid, string>());

        public Task<Guid?> GetOpenShiftIdAsync(CancellationToken cancellationToken = default) => Task.FromResult<Guid?>(null);

        public Task ReleaseDeviceAsync(Guid deviceId, CancellationToken cancellationToken = default) { Released.Add(deviceId); return Task.CompletedTask; }
    }

    private sealed class Uow(Outages outages) : IUnitOfWork
    {
        public Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
        {
            if (outages.PendingBeat is { } beat) { outages.Beat = beat; outages.PendingBeat = null; }
            return Task.FromResult(1);
        }
    }

    private sealed class NoAudit : IAuditTrail
    {
        public void Record(Guid actorUserId, string action, string entityType, string entityId, string? details = null) { }
    }

    private sealed class SystemAudit : ISystemAuditTrail
    {
        public void Record(string action, string entityType, string entityId, string? details = null) { }
    }

    [Fact]
    public async Task The_heartbeat_moves_in_the_same_save_that_closes_the_sessions()
    {
        var now = new DateTimeOffset(2026, 12, 3, 10, 0, 0, TimeSpan.Zero);
        var outages = new Outages { Beat = now.AddHours(-3) };
        var session = new Session(Guid.NewGuid(), Guid.NewGuid(), PlayType.Single, 60m);
        outages.Active.Add(session);
        var handler = new PowerOutageHandler(outages, null!, new Uow(outages), new NoAudit(), new SystemAudit());

        var result = await handler.RecoverAsync(now, TimeSpan.FromMinutes(10));

        Assert.True(result.OutageDetected);
        Assert.Equal(1, result.SessionsFlagged);
        Assert.Equal(SessionStatus.Completed, session.Status);
        Assert.Equal(now, outages.Beat);
        Assert.Equal(0, outages.ImmediateSaves);   // no second write that could fail on its own
    }

    [Fact]
    public async Task A_failed_heartbeat_write_cannot_leave_closed_sessions_with_a_stale_beat()
    {
        var now = new DateTimeOffset(2026, 12, 3, 10, 0, 0, TimeSpan.Zero);
        var outages = new Outages { Beat = now.AddHours(-3), ImmediateSaveThrows = true };
        outages.Active.Add(new Session(Guid.NewGuid(), Guid.NewGuid(), PlayType.Single, 60m));
        var handler = new PowerOutageHandler(outages, null!, new Uow(outages), new NoAudit(), new SystemAudit());

        await handler.RecoverAsync(now, TimeSpan.FromMinutes(10));

        Assert.Equal(now, outages.Beat);
    }
}
