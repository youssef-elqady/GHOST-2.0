using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace GHOST.SqlServer.Tests;

/// <summary>Helpers for the CI SQL Server tests. They only append rows to the guarded GHOST_IT_*/GHOST_SCRATCH_* database.</summary>
internal static class CiSupport
{
    /// <summary>A new Active session whose first segment and the session itself started <paramref name="ago"/> before now.</summary>
    internal static async Task<(Guid SessionId, DateTimeOffset Start)> NewSessionStartedAsync(Guid shiftId, TimeSpan ago, int? timeLimitMinutes = null)
    {
        var start = DateTimeOffset.UtcNow - ago;
        Guid sessionId;
        await using (var db = ScratchDb.NewContext())
        {
            var device = new Device("CI-" + Guid.NewGuid().ToString("N")[..8], "PS5");
            db.Devices.Add(device);
            var session = new Session(shiftId, device.Id, PlayType.Single, 60m, timeLimitMinutes);
            db.Sessions.Add(session);
            await db.SaveChangesAsync();
            sessionId = session.Id;
        }

        await using (var db = ScratchDb.NewContext())
        {
            // Test-only seeding on the throwaway CI database: put the start in the past so outage windows fit inside the session.
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.SessionSegments SET StartedAt = {start} WHERE SessionId = {sessionId}");
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.Sessions SET CreatedAt = {start} WHERE Id = {sessionId}");
        }

        return (sessionId, start);
    }

    internal static async Task<Session> LoadSessionAsync(GHOST.Infrastructure.Persistence.GHOSTDbContext db, Guid id)
        => await db.Sessions.Include(s => s.Segments).ThenInclude(s => s.Pauses).SingleAsync(s => s.Id == id);

    /// <summary>Marks an outage on a freshly loaded session and saves, like one recovery pass in its own request.</summary>
    internal static async Task MarkOutageAsync(Guid sessionId, DateTimeOffset last, DateTimeOffset recovered)
    {
        await using var db = ScratchDb.NewContext();
        var s = await LoadSessionAsync(db, sessionId);
        s.MarkPowerOutage(last, recovered);
        await db.SaveChangesAsync();
    }

    /// <summary>Closes a session after a power cut, the way the recovery pass does at start-up.</summary>
    internal static async Task CloseAfterOutageAsync(Guid sessionId, Guid endShiftId)
    {
        await using var db = ScratchDb.NewContext();
        var s = await LoadSessionAsync(db, sessionId);
        s.CloseAfterOutage(endShiftId);
        await db.SaveChangesAsync();
    }

    /// <summary>Ends a session normally, the way a cashier does at the counter.</summary>
    internal static async Task CompleteSessionAsync(Guid sessionId, Guid endShiftId)
    {
        await using var db = ScratchDb.NewContext();
        var s = await LoadSessionAsync(db, sessionId);
        s.CompleteSession(endShiftId);
        await db.SaveChangesAsync();
    }

    /// <summary>
    /// Test-only seeding on the throwaway CI database: clears the outage review flag after an outage window was used to
    /// write a closed pause with exact instants, so the session is an ordinary running session again.
    /// </summary>
    internal static async Task ClearOutageReviewAsync(Guid sessionId)
    {
        await using var db = ScratchDb.NewContext();
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE dbo.Sessions SET NeedsReview = 0, OutageStartedAt = NULL, OutageEndedAt = NULL WHERE Id = {sessionId}");
    }

    internal static async Task<(int Pauses, TimeSpan Billable)> ReadAsync(Guid sessionId, DateTimeOffset upTo)
    {
        await using var db = ScratchDb.NewContext();
        var s = await LoadSessionAsync(db, sessionId);
        return (s.Segments.Sum(x => x.Pauses.Count), s.GetTotalBillableDuration(upTo));
    }

    internal sealed record Approved(
        TimeSpan Billable, decimal Amount, string Status, List<(DateTimeOffset Start, DateTimeOffset? End)> Pauses);

    /// <summary>Admin approval in its own request: load, ApproveAfterOutage, save. Returns what a fresh read shows afterwards.</summary>
    internal static async Task<Approved> ApproveAsync(Guid sessionId, Guid shiftId, DateTimeOffset actualEnd)
    {
        await using (var db = ScratchDb.NewContext())
        {
            var admin = await ScratchDb.SeedUserAsync("adm");
            var s = await LoadSessionAsync(db, sessionId);
            s.ApproveAfterOutage(admin, shiftId, actualEnd, actualEnd.AddMinutes(1));
            await db.SaveChangesAsync();
        }
        await using var check = ScratchDb.NewContext();
        var after = await LoadSessionAsync(check, sessionId);
        var pauses = after.Segments.SelectMany(x => x.Pauses).OrderBy(p => p.StartedAt).Select(p => (p.StartedAt, p.EndedAt)).ToList();
        return new Approved(after.GetTotalBillableDuration(actualEnd), after.GetTotalAmount(actualEnd), after.Status.ToString(), pauses);
    }
}
