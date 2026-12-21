using GHOST.Application.Abstractions.Auditing;
using GHOST.Application.Sales;
using GHOST.Application.Sessions;
using GHOST.Domain.Enums;
using GHOST.Infrastructure.Persistence;
using GHOST.Infrastructure.Persistence.Repositories;
using Microsoft.EntityFrameworkCore;

namespace GHOST.SqlServer.Tests;

/// <summary>
/// Item 8 (owner, 21 Dec 2026) against a real SQL Server, the way the venue runs it: a pause extends a timed session's
/// limit instead of eating the player's time, and the invoice prints the play time that was billed, never the wall
/// clock. Only the guarded GHOST_IT_*/GHOST_SCRATCH_* database is touched, and only rows these tests create.
/// </summary>
public sealed class SessionTimingSqlServerTests : IAsyncLifetime
{
    public Task InitializeAsync() => ScratchDb.EnterAsync();

    public Task DisposeAsync() => ScratchDb.LeaveAsync();

    [ScratchFact]
    public async Task A_45_minute_session_with_10_minutes_of_pause_is_closed_at_55_minutes_and_bills_45()
    {
        var (_, _, shiftId) = await ScratchDb.SeedOpenShiftAsync();
        var (sessionId, start) = await CiSupport.NewSessionStartedAsync(shiftId, TimeSpan.FromMinutes(65), timeLimitMinutes: 45);

        // A real 10-minute pause inside the session, stored the way the app stores one. The outage path is used only to
        // write a closed pause with exact instants on the throwaway database; its review flag is then cleared so the
        // session is an ordinary running session again.
        await CiSupport.MarkOutageAsync(sessionId, start.AddMinutes(20), start.AddMinutes(30));
        await CiSupport.ClearOutageReviewAsync(sessionId);

        var early = await NewSweep().HandleAsync(start.AddMinutes(54));
        Assert.Equal(0, early.Closed);

        var closed = await NewSweep().HandleAsync(start.AddMinutes(55));
        Assert.Equal(1, closed.Closed);

        await using var db = ScratchDb.NewContext();
        var session = await CiSupport.LoadSessionAsync(db, sessionId);
        var segment = session.Segments.Single();
        Assert.Equal(SessionStatus.Completed, session.Status);
        Assert.Equal(start.AddMinutes(55), segment.EndedAt);
        Assert.Equal(TimeSpan.FromMinutes(45), session.GetTotalBillableDuration(start.AddHours(3)));
        Assert.Equal(45m, session.GetTotalAmount(start.AddHours(3)));
    }

    [ScratchFact]
    public async Task The_admin_outage_notice_prices_the_pauses_and_does_not_overstate()
    {
        var (_, _, shiftId) = await ScratchDb.SeedOpenShiftAsync();
        var (sessionId, start) = await CiSupport.NewSessionStartedAsync(shiftId, TimeSpan.FromMinutes(60));

        // The staff paused the session for ten minutes, then the PC died twenty minutes in: five minutes played before
        // the pause and five after, so ten minutes are owed. The Admin's notice must say ten, not twenty.
        await CiSupport.MarkOutageAsync(sessionId, start.AddMinutes(5), start.AddMinutes(15));
        await CiSupport.ClearOutageReviewAsync(sessionId);
        await CiSupport.MarkOutageAsync(sessionId, start.AddMinutes(20), start.AddMinutes(50));
        await CiSupport.CloseAfterOutageAsync(sessionId, shiftId);

        await using var db = ScratchDb.NewContext();
        var handler = new PowerOutageHandler(
            new OutageRepository(db), new SessionRepository(db), new UnitOfWork(db), new AuditTrail(db), new QuietSystemAudit());
        var notices = await handler.ListNoticesAsync(CancellationToken.None);

        var notice = notices.Single(n => n.SessionId == sessionId);
        Assert.Equal(TimeSpan.FromMinutes(10).TotalSeconds, notice.BillableSeconds);
        Assert.Equal(10m, notice.TotalAmount);
    }

    [ScratchFact]
    public async Task The_device_report_counts_played_time_and_not_paused_time()
    {
        var (_, _, shiftId) = await ScratchDb.SeedOpenShiftAsync();
        var (sessionId, start) = await CiSupport.NewSessionStartedAsync(shiftId, TimeSpan.FromMinutes(60));

        // A twenty-minute pause inside the hour: the session ends at its normal end, so forty minutes were played and
        // forty pounds are owed at the hourly rate of 60.
        await CiSupport.MarkOutageAsync(sessionId, start.AddMinutes(10), start.AddMinutes(30));
        await CiSupport.ClearOutageReviewAsync(sessionId);
        await CiSupport.CompleteSessionAsync(sessionId, shiftId);

        Guid deviceId;
        await using (var db = ScratchDb.NewContext())
            deviceId = await db.Sessions.Where(s => s.Id == sessionId).Select(s => s.Segments.First().DeviceId).SingleAsync();

        await using var reports = ScratchDb.NewContext();
        var rows = await new ReportQueries(reports).GetDeviceReportAsync(start.AddMinutes(-1), start.AddMinutes(120), CancellationToken.None);
        var row = rows.Single(r => r.DeviceId == deviceId);

        Assert.Equal(0.67m, row.Hours);
        // The session ends a fraction of a second past the minute (the test's own database round trips take that long),
        // so the money is asserted with that tolerance rather than pretending the clock stopped.
        Assert.InRange(row.Revenue, 40m, 40.05m);
    }

    [ScratchFact]
    public async Task A_fully_paused_session_prints_no_play_time_on_its_invoice()
    {
        var (_, staff, shiftId) = await ScratchDb.SeedOpenShiftAsync();
        var (sessionId, start) = await CiSupport.NewSessionStartedAsync(shiftId, TimeSpan.FromMinutes(60));
        var end = start.AddMinutes(60);

        // Paused for the whole session, then closed at the end: no play time was ever billed.
        await CiSupport.MarkOutageAsync(sessionId, start, end);
        var approved = await CiSupport.ApproveAsync(sessionId, shiftId, end);
        Assert.Equal(TimeSpan.Zero, approved.Billable);
        Assert.Equal(0m, approved.Amount);

        var checkout = await ScratchDb.CheckoutWithRetryAsync(new CheckoutCommand(
            shiftId, staff, false, Array.Empty<SaleLineInput>(), sessionId, null, "item8-" + Guid.NewGuid()));
        Assert.True(checkout.IsSuccess, checkout.IsSuccess ? "" : checkout.Error);

        await using var db = ScratchDb.NewContext();
        var gaming = await new SaleGamingQueries(db).GetAsync(checkout.Value!.Id, CancellationToken.None);
        Assert.NotNull(gaming);
        // The invoice line says no play time was played. The wall clock (an hour) is not play time and must not print.
        Assert.Equal(0, gaming!.BillableSeconds);
        Assert.All(gaming.Segments, segment => Assert.Equal(0, segment.BillableSeconds));
    }

    private static AutoCloseTimedSessionsHandler NewSweep()
    {
        var db = ScratchDb.NewContext();
        return new AutoCloseTimedSessionsHandler(new SessionRepository(db), new UnitOfWork(db), new QuietSystemAudit());
    }

    private sealed class QuietSystemAudit : ISystemAuditTrail
    {
        public void Record(string action, string entityType, string entityId, string? newValuesJson = null)
        {
        }
    }
}
