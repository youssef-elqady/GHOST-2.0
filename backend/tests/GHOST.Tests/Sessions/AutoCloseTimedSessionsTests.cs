using GHOST.Application.Abstractions.Auditing;
using GHOST.Application.Abstractions.Persistence;
using GHOST.Application.Sessions;
using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Domain.Exceptions;

namespace GHOST.Tests.Sessions;

/// <summary>
/// The owner's rule (5 Dec 2026): when a session's chosen time runs out and nobody extended it, the session closes by
/// itself at that exact moment. These tests pin the money: the bill is the same figure a staff member would get ending
/// it by hand at that second, nothing is charged twice, and a session is never closed early or left half-closed.
/// </summary>
public sealed class AutoCloseTimedSessionsTests
{
    private static Session NewSession(int? limit, decimal rate = 60m) =>
        new(Guid.NewGuid(), Guid.NewGuid(), PlayType.Single, rate, limit);

    [Fact]
    public void The_end_time_is_the_session_start_plus_the_chosen_minutes()
    {
        var session = NewSession(60);
        Assert.Equal(session.StartedAt.AddMinutes(60), session.TimeLimitEndsAt);
        Assert.Null(NewSession(null).TimeLimitEndsAt);
    }

    [Fact]
    public void It_never_closes_before_the_end_time()
    {
        var session = NewSession(60);
        Assert.Throws<BusinessRuleValidationException>(() =>
            session.CloseAtTimeLimit(Guid.NewGuid(), session.StartedAt.AddMinutes(59)));
        Assert.Equal(SessionStatus.Active, session.Status);
    }

    [Fact]
    public void It_closes_at_the_exact_end_time_and_bills_the_time_used_up_to_it()
    {
        var session = NewSession(60);
        var endsAt = session.TimeLimitEndsAt!.Value;
        // What the same second would cost if a staff member ended the session by hand right then.
        var billIfEndedByHand = session.GetTotalAmount(endsAt);

        session.CloseAtTimeLimit(Guid.NewGuid(), endsAt);

        Assert.Equal(SessionStatus.Completed, session.Status);
        Assert.Equal(endsAt, session.Segments.Single().EndedAt);
        var afterEnd = endsAt.AddMinutes(1);
        Assert.Equal(billIfEndedByHand, session.GetTotalAmount(afterEnd));
        Assert.Equal(60m, session.GetTotalAmount(afterEnd)); // 60 minutes at 60 EGP/h
    }

    [Fact]
    public void A_paused_session_still_closes_at_the_end_time_and_the_open_pause_closes_with_it()
    {
        var session = NewSession(60);
        var t0 = session.StartedAt;
        session.PauseActiveDevice();

        session.CloseAtTimeLimit(Guid.NewGuid(), t0.AddMinutes(60));

        Assert.Equal(SessionStatus.Completed, session.Status);
        Assert.Equal(t0.AddMinutes(60), session.Segments.Single().EndedAt);
        // The whole hour was paused, so the bill is the time before the pause: nothing but the instant it started.
        Assert.Equal(0m, session.GetTotalAmount(t0.AddMinutes(61)));
        Assert.False(session.Segments.Single().Pauses.Single().IsActive);
    }

    [Fact]
    public void A_session_waiting_for_an_outage_review_is_left_alone()
    {
        var session = NewSession(60);
        var t0 = session.StartedAt;
        session.MarkPowerOutage(t0.AddMinutes(10), t0.AddMinutes(70));

        Assert.Throws<BusinessRuleValidationException>(() =>
            session.CloseAtTimeLimit(Guid.NewGuid(), t0.AddHours(2)));
        Assert.Equal(SessionStatus.Active, session.Status);
    }

    [Fact]
    public void Closing_twice_is_refused_so_nothing_is_charged_twice()
    {
        var session = NewSession(30);
        var endsAt = session.TimeLimitEndsAt!.Value;
        session.CloseAtTimeLimit(Guid.NewGuid(), endsAt);

        Assert.Throws<BusinessRuleValidationException>(() => session.CloseAtTimeLimit(Guid.NewGuid(), endsAt));
        Assert.Single(session.Segments);
    }

    [Fact]
    public async Task The_sweep_closes_a_due_session_frees_the_device_and_saves_once()
    {
        var session = NewSession(60);
        var device = DeviceInUse();
        var repository = new FakeSessionRepository(session, device, openShiftId: Guid.NewGuid());
        var unitOfWork = new FakeUnitOfWork();
        var audit = new FakeSystemAudit();
        var handler = new AutoCloseTimedSessionsHandler(repository, unitOfWork, audit);

        var result = await handler.HandleAsync(session.StartedAt.AddMinutes(60));

        Assert.Equal(1, result.Closed);
        Assert.Equal(0, result.WaitingForShift);
        Assert.Equal(SessionStatus.Completed, session.Status);
        Assert.Equal(DeviceStatus.Available, device.Status);
        Assert.Equal(1, unitOfWork.SaveCalls);
        Assert.Contains(audit.Actions, action => action == "Session.ClosedAtTimeLimit");
    }

    [Fact]
    public async Task Nothing_happens_before_the_time_runs_out()
    {
        var session = NewSession(60);
        var repository = new FakeSessionRepository(session, DeviceInUse(), Guid.NewGuid());
        var unitOfWork = new FakeUnitOfWork();
        var handler = new AutoCloseTimedSessionsHandler(repository, unitOfWork, new FakeSystemAudit());

        var result = await handler.HandleAsync(session.StartedAt.AddMinutes(59));

        Assert.Equal(0, result.Closed);
        Assert.Equal(SessionStatus.Active, session.Status);
        Assert.Equal(0, unitOfWork.SaveCalls);
    }

    [Fact]
    public async Task With_no_open_shift_the_session_stays_active_for_a_later_sweep()
    {
        var session = NewSession(60);
        var device = DeviceInUse();
        var repository = new FakeSessionRepository(session, device, openShiftId: null);
        var unitOfWork = new FakeUnitOfWork();
        var handler = new AutoCloseTimedSessionsHandler(repository, unitOfWork, new FakeSystemAudit());

        var result = await handler.HandleAsync(session.StartedAt.AddMinutes(90));

        Assert.Equal(0, result.Closed);
        Assert.Equal(1, result.WaitingForShift);
        Assert.Equal(SessionStatus.Active, session.Status);
        Assert.Equal(DeviceStatus.Running, device.Status);
        Assert.Equal(0, unitOfWork.SaveCalls);
    }

    [Fact]
    public async Task An_untimed_session_is_never_closed()
    {
        var session = NewSession(null);
        var repository = new FakeSessionRepository(session, DeviceInUse(), Guid.NewGuid());
        var unitOfWork = new FakeUnitOfWork();
        var handler = new AutoCloseTimedSessionsHandler(repository, unitOfWork, new FakeSystemAudit());

        var result = await handler.HandleAsync(session.StartedAt.AddDays(2));

        Assert.Equal(0, result.Closed);
        Assert.Equal(SessionStatus.Active, session.Status);
        Assert.Equal(0, unitOfWork.SaveCalls);
    }

    [Fact]
    public void A_move_to_another_device_is_refused_once_the_chosen_time_has_run_out()
    {
        var session = NewSession(60);
        var endsAt = session.TimeLimitEndsAt!.Value;

        // The sweep had not run yet (an API restart, a slow save): the paid time was already over.
        Assert.Throws<BusinessRuleValidationException>(() =>
            session.TransferToDevice(Guid.NewGuid(), PlayType.Single, 60m, endsAt.AddMinutes(1)));

        Assert.Single(session.Segments);
        Assert.Equal(SessionStatus.Active, session.Status);
    }

    [Fact]
    public void A_play_type_change_is_refused_once_the_chosen_time_has_run_out()
    {
        var session = NewSession(60);
        var endsAt = session.TimeLimitEndsAt!.Value;

        Assert.Throws<BusinessRuleValidationException>(() =>
            session.ChangePlayType(PlayType.Movie, 80m, endsAt.AddMinutes(1)));

        Assert.Single(session.Segments);
        Assert.Equal(PlayType.Single, session.Segments.Single().PlayType);
    }

    [Fact]
    public void A_move_before_the_chosen_time_runs_out_still_works()
    {
        var session = NewSession(60);
        var endsAt = session.TimeLimitEndsAt!.Value;

        session.TransferToDevice(Guid.NewGuid(), PlayType.Single, 60m, endsAt.AddMinutes(-1));

        Assert.Equal(2, session.Segments.Count);
        Assert.Equal(1, session.Segments.Count(segment => segment.IsActive));
    }

    [Fact]
    public async Task The_sweep_still_closes_a_session_at_its_limit_after_a_refused_move()
    {
        var session = NewSession(60);
        var endsAt = session.TimeLimitEndsAt!.Value;
        Assert.Throws<BusinessRuleValidationException>(() =>
            session.TransferToDevice(Guid.NewGuid(), PlayType.Single, 60m, endsAt.AddMinutes(1)));

        var device = DeviceInUse();
        var repository = new FakeSessionRepository(session, device, openShiftId: Guid.NewGuid());
        var unitOfWork = new FakeUnitOfWork();
        var handler = new AutoCloseTimedSessionsHandler(repository, unitOfWork, new FakeSystemAudit());

        var result = await handler.HandleAsync(endsAt.AddMinutes(1));

        Assert.Equal(1, result.Closed);
        Assert.Equal(SessionStatus.Completed, session.Status);
        Assert.Equal(DeviceStatus.Available, device.Status);
        // The hour the customer paid for, and nothing after it however long the sweep was late.
        Assert.Equal(60m, session.GetTotalAmount(endsAt.AddHours(3)));
    }

    private static Device DeviceInUse()
    {
        var device = new Device("PS5-1", "Room 1");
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
            => Task.FromResult<IReadOnlyList<Session>>(
                _session.Status == SessionStatus.Active && _session.TimeLimitMinutes is not null ? [_session] : []);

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
            => Task.FromResult<Session?>(null);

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
            return Task.FromResult(1);
        }
    }

    private sealed class FakeSystemAudit : ISystemAuditTrail
    {
        public List<string> Actions { get; } = [];

        public void Record(string action, string entityType, string entityId, string? newValuesJson = null)
            => Actions.Add(action);
    }
}
