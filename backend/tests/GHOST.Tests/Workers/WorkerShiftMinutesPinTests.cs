using GHOST.Domain.Entities;
using GHOST.Infrastructure.Persistence;
using GHOST.Infrastructure.Persistence.Repositories;
using Microsoft.EntityFrameworkCore;

namespace GHOST.Tests.Workers;

/// <summary>
/// PIN ONLY. This records what the payroll figure does today; it does not bless it.
/// A shift left open for days keeps counting up to the moment payroll is calculated, with no cap: the minutes are
/// (closedAt ?? now) - openedAt, so a forgotten shift pays for every hour it was forgotten. The owner decides whether
/// that is the money rule he wants (asked 4 Dec 2026); until he answers, nothing here changes and this test must stay
/// green exactly as written. If it ever fails, the payroll number changed and he has to hear about it.
/// </summary>
public sealed class WorkerShiftMinutesPinTests
{
    private static GHOSTDbContext NewDb()
        => new(new DbContextOptionsBuilder<GHOSTDbContext>()
            .UseInMemoryDatabase($"worker-minutes-{Guid.NewGuid()}")
            .Options);

    [Fact]
    public async Task An_open_shift_keeps_counting_up_to_now_with_no_cap()
    {
        var now = DateTimeOffset.Parse("2026-12-04T18:00:00+00:00");
        var staff = Guid.NewGuid();
        using var db = NewDb();

        // Opened three days ago and never closed: 72 hours of minutes so far.
        var day = new BusinessDay(new DateOnly(2026, 12, 1));
        var shift = day.OpenShift(staff, 250m);
        db.BusinessDays.Add(day);
        await db.SaveChangesAsync();

        // The aggregate stamps OpenedAt from the real clock, so move it back explicitly to make the three days deterministic.
        var openedAt = now.AddDays(-3);
        var stored = await db.Set<Shift>().SingleAsync(x => x.Id == shift.Id);
        db.Entry(stored).Property(nameof(Shift.OpenedAt)).CurrentValue = openedAt;
        await db.SaveChangesAsync();

        var store = new WorkerStore(db);
        var minutes = await store.ShiftMinutesByUserAsync(
            DateTimeOffset.Parse("2026-12-01T00:00:00+00:00"), DateTimeOffset.Parse("2027-01-01T00:00:00+00:00"), now);

        // Current behaviour: 3 days x 24 h x 60 = 4320 minutes, and it would keep growing every day the shift stays open.
        Assert.Equal(4320m, minutes[staff]);
    }

    [Fact]
    public async Task A_closed_shift_counts_its_own_length()
    {
        var now = DateTimeOffset.Parse("2026-12-04T18:00:00+00:00");
        var staff = Guid.NewGuid();
        using var db = NewDb();

        var day = new BusinessDay(new DateOnly(2026, 12, 1));
        var shift = day.OpenShift(staff, 250m);
        db.BusinessDays.Add(day);
        await db.SaveChangesAsync();

        var stored = await db.Set<Shift>().SingleAsync(x => x.Id == shift.Id);
        db.Entry(stored).Property(nameof(Shift.OpenedAt)).CurrentValue = now.AddHours(-8);
        db.Entry(stored).Property(nameof(Shift.ClosedAt)).CurrentValue = now.AddHours(-2);
        await db.SaveChangesAsync();

        var store = new WorkerStore(db);
        var minutes = await store.ShiftMinutesByUserAsync(
            DateTimeOffset.Parse("2026-12-01T00:00:00+00:00"), DateTimeOffset.Parse("2027-01-01T00:00:00+00:00"), now);

        Assert.Equal(360m, minutes[staff]);
    }
}
