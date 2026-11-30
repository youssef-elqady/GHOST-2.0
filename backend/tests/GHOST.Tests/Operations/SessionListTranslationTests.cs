using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Application.Reads;
using GHOST.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace GHOST.Tests.Operations;

/// <summary>The session list (with end time and invoice) must translate to SQL. A fake server is used: the connection fails, but an untranslatable query fails first.</summary>
public sealed class SessionListTranslationTests
{
    [Fact]
    public async Task SessionList_Translates()
    {
        var options = new DbContextOptionsBuilder<GHOSTDbContext>()
            .UseSqlServer("Server=none.invalid;Database=x;User Id=a;Password=b;TrustServerCertificate=True;Connect Timeout=1").Options;
        await using var db = new GHOSTDbContext(options);
        var queries = new OperationsReadQueries(db);

        var error = await Record.ExceptionAsync(() => queries.ListSessionsAsync(new SessionFilter(null, null, null, null, null), null, 1, 25, CancellationToken.None));

        Assert.DoesNotContain("could not be translated", error?.Message ?? string.Empty);
    }

    [Fact]
    public async Task SessionList_NeedsReviewFilter_Translates()
    {
        var options = new DbContextOptionsBuilder<GHOSTDbContext>()
            .UseSqlServer("Server=none.invalid;Database=x;User Id=a;Password=b;TrustServerCertificate=True;Connect Timeout=1").Options;
        await using var db = new GHOSTDbContext(options);
        var queries = new OperationsReadQueries(db);

        var error = await Record.ExceptionAsync(() => queries.ListSessionsAsync(new SessionFilter(null, null, null, null, null, true), null, 1, 25, CancellationToken.None));

        Assert.DoesNotContain("could not be translated", error?.Message ?? string.Empty);
    }

    [Fact]
    public async Task SessionList_NeedsReviewFilter_ReturnsOnlyActiveSessionsWaitingForReview()
    {
        var staff = Guid.NewGuid();
        var shift = new BusinessDay(new DateOnly(2026, 11, 29)).OpenShift(staff, 100m);
        var waiting = new Session(shift.Id, Guid.NewGuid(), PlayType.Single, 60m);
        waiting.MarkPowerOutage(DateTimeOffset.UtcNow.AddSeconds(1), DateTimeOffset.UtcNow.AddMinutes(1));
        var normal = new Session(shift.Id, Guid.NewGuid(), PlayType.Single, 60m);

        await using var db = new GHOSTDbContext(new DbContextOptionsBuilder<GHOSTDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString("N")).Options);
        db.Shifts.Add(shift);
        db.Sessions.AddRange(waiting, normal);
        await db.SaveChangesAsync();
        var queries = new OperationsReadQueries(db);

        var only = await queries.ListSessionsAsync(new SessionFilter(null, null, null, null, null, true), null, 1, 25, CancellationToken.None);
        var all = await queries.ListSessionsAsync(new SessionFilter(null, null, null, null, null), null, 1, 25, CancellationToken.None);

        Assert.Equal(1, only.TotalCount);
        Assert.Equal(waiting.Id, only.Items.Single().Id);
        Assert.Equal(2, all.TotalCount);
    }
}
