using GHOST.Application.Abstractions.Auditing;
using GHOST.Application.Abstractions.Persistence;
using GHOST.Application.Sessions;
using GHOST.Domain.Common;
using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Domain.Exceptions;

namespace GHOST.Tests.Sessions;

/// <summary>
/// Item 8 (owner, 21 Dec 2026): the chosen time limit counts the player's play time, so a pause extends the limit
/// instead of eating the player's time. A 45-minute session with 10 minutes of pause gives the player 45 minutes of
/// play and ends after 55 real minutes. The clock is moved for the whole class; this collection runs alone.
/// </summary>
[Collection("clock")]
public sealed class TimedSessionPauseExtendsLimitTests : IDisposable
{
    public TimedSessionPauseExtendsLimitTests() => GhostClock.SetOffset(TimeSpan.Zero);

    public void Dispose() => GhostClock.SetOffset(TimeSpan.Zero);

    private static Session NewSession(int? limit, decimal rate = 60m) =>
        new(Guid.NewGuid(), Guid.NewGuid(), PlayType.Single, rate, limit);

    private static void ClockAt(DateTimeOffset instant) => GhostClock.SetOffset(instant - DateTimeOffset.UtcNow);

    private static void RealClock() => GhostClock.SetOffset(TimeSpan.Zero);

    [Fact]
    public void A_45_minute_session_with_10_minutes_of_pause_gives_45_minutes_of_play_and_ends_after_55()
    {
        var session = NewSession(45);
        var start = session.StartedAt;

        ClockAt(start.AddMinutes(20));
        session.PauseActiveDevice();
        ClockAt(start.AddMinutes(30));
        session.ResumeActiveDevice();
        RealClock();

        // 54 real minutes have gone by but only 44 were played: one minute of play is still owed, so the session is
        // not over and must not be closed.
        Assert.True(
            session.GetTotalBillableDuration(start.AddMinutes(54)) < TimeSpan.FromMinutes(45),
            "54 real minutes with a 10-minute pause are only 44 minutes of play");
        Assert.Throws<BusinessRuleValidationException>(() =>
            session.CloseAtTimeLimit(Guid.NewGuid(), start.AddMinutes(54)));

        // At 55 real minutes the player has played exactly 45, and that is when the session ends.
        session.CloseAtTimeLimit(Guid.NewGuid(), start.AddMinutes(55));

        Assert.Equal(SessionStatus.Completed, session.Status);
        var endedAt = session.Segments.Single().EndedAt!.Value;
        Assert.InRange(endedAt, start.AddMinutes(55).AddSeconds(-1), start.AddMinutes(55).AddSeconds(1));

        var played = session.GetTotalBillableDuration(start.AddHours(5));
        Assert.InRange(played, TimeSpan.FromMinutes(45).Subtract(TimeSpan.FromSeconds(1)), TimeSpan.FromMinutes(45));
        Assert.Equal(45m, session.GetTotalAmount(start.AddHours(5)));
    }

    [Fact]
    public void A_pause_holds_the_limit_so_a_session_left_paused_never_runs_out_of_time()
    {
        var session = NewSession(45);
        var start = session.StartedAt;

        ClockAt(start.AddMinutes(20));
        session.PauseActiveDevice();
        RealClock();

        // Paused after 20 minutes of play and left there: no play is being used up, so the limit cannot run out.
        Assert.Throws<BusinessRuleValidationException>(() =>
            session.CloseAtTimeLimit(Guid.NewGuid(), start.AddHours(3)));
        Assert.True(
            session.GetTotalBillableDuration(start.AddHours(3)) < TimeSpan.FromMinutes(21),
            "a paused session plays no time");

        // The countdown holds: no play is being used up, so there is nothing for the limit to count down.

        // Resumed after 10 minutes of pause: the remaining 25 minutes of play start counting again.
        ClockAt(start.AddMinutes(30));
        session.ResumeActiveDevice();
        RealClock();

        // Resumed at 30: 20 minutes were played and 25 are left, so the limit now ends at 55, not at the wall-clock 45.
        var endsAt = session.GetTimeLimitEndsAt(start.AddMinutes(30));
        Assert.NotNull(endsAt);
        Assert.InRange(endsAt!.Value, start.AddMinutes(55).AddSeconds(-1), start.AddMinutes(55).AddSeconds(1));

        Assert.Throws<BusinessRuleValidationException>(() =>
            session.CloseAtTimeLimit(Guid.NewGuid(), start.AddMinutes(54)));
        session.CloseAtTimeLimit(Guid.NewGuid(), start.AddMinutes(55));

        Assert.Equal(45m, session.GetTotalAmount(start.AddHours(5)));
    }

    [Fact]
    public async Task The_sweep_waits_for_the_player_not_for_the_wall_clock()
    {
        var session = NewSession(45);
        var start = session.StartedAt;

        ClockAt(start.AddMinutes(20));
        session.PauseActiveDevice();
        ClockAt(start.AddMinutes(30));
        session.ResumeActiveDevice();
        RealClock();

        var device = DeviceInUse();
        var repository = new FakeSessionRepository(session, device, Guid.NewGuid());
        var handler = new AutoCloseTimedSessionsHandler(repository, new FakeUnitOfWork(), new FakeSystemAudit());

        // The old wall-clock end (45 minutes) has passed, but the player still has a minute of play.
        var early = await handler.HandleAsync(start.AddMinutes(45));
        Assert.Equal(0, early.Closed);
        Assert.Equal(SessionStatus.Active, session.Status);

        var atTheEnd = await handler.HandleAsync(start.AddMinutes(55));
        Assert.Equal(1, atTheEnd.Closed);
        Assert.Equal(SessionStatus.Completed, session.Status);
        Assert.Equal(DeviceStatus.Available, device.Status);
    }

    [Fact]
    public void A_paused_session_at_its_limit_is_still_closed_at_the_moment_it_ran_out()
    {
        var session = NewSession(45);
        var start = session.StartedAt;

        // Play 45 minutes, then pause: the limit ran out at 45 and the pause came after it.
        ClockAt(start.AddMinutes(45));
        session.PauseActiveDevice();
        RealClock();

        session.CloseAtTimeLimit(Guid.NewGuid(), start.AddMinutes(50));

        Assert.Equal(SessionStatus.Completed, session.Status);
        Assert.Equal(start.AddMinutes(45), session.Segments.Single().EndedAt);
        Assert.Equal(45m, session.GetTotalAmount(start.AddHours(5)));
        // The pause row is kept and never rewritten to before it started.
        var pause = session.Segments.Single().Pauses.Single();
        Assert.Equal(pause.StartedAt, pause.EndedAt);
    }

    private static Device DeviceInUse()
    {
        var device = new Device("PS5-item8", "Room 1");
        device.SetRate(PlayType.Single, 60m);
        device.MarkAsRunning(PlayType.Single);
        return device;
    }

    private sealed class FakeSessionRepository : ISessionRepository
    {
        private readonly Session _session;
        private readonly Device _device;
        private readonly Guid? _openShiftId;

        public FakeSessionRepository(Session session, Device device, Guid? openShiftId)
        {
            _session = session;
            _device = device;
            _openShiftId = openShiftId;
        }

        public Task<IReadOnlyList<Session>> ListActiveTimedSessionsAsync(CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<Session>>(new[] { _session });

        public Task<Guid?> GetOpenShiftIdAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(_openShiftId);

        public Task ReleaseDeviceAsync(Guid deviceId, CancellationToken cancellationToken = default)
        {
            // The fake holds the one device the session runs on.
            _device.MarkAsAvailable();
            return Task.CompletedTask;
        }

        public Task<Session?> GetByIdAsync(Guid sessionId, CancellationToken cancellationToken = default)
            => Task.FromResult<Session?>(sessionId == _session.Id ? _session : null);

        public Task<Session?> GetActiveByDeviceAsync(Guid deviceId, CancellationToken cancellationToken = default)
            => Task.FromResult<Session?>(deviceId == _device.Id ? _session : null);

        public Task<Device?> GetDeviceForStartAsync(Guid deviceId, CancellationToken cancellationToken = default)
            => Task.FromResult<Device?>(deviceId == _device.Id ? _device : null);

        public Task<Shift?> GetShiftAsync(Guid shiftId, CancellationToken cancellationToken = default)
            => Task.FromResult<Shift?>(null);

        public Task AddAsync(Session session, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class FakeUnitOfWork : IUnitOfWork
    {
        public int SaveCalls { get; private set; }

        public Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
        {
            SaveCalls++;
            return Task.FromResult(0);
        }
    }

    private sealed class FakeSystemAudit : ISystemAuditTrail
    {
        public List<string> Actions { get; } = new();

        public void Record(string action, string entityType, string entityId, string? newValuesJson = null)
            => Actions.Add(action);
    }
}
