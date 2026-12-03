using GHOST.Application.BusinessDays.OpenShift;
using GHOST.Domain.Entities;
using GHOST.Infrastructure.Persistence;
using GHOST.Infrastructure.Persistence.Repositories;
using Microsoft.EntityFrameworkCore;

namespace GHOST.Tests;

/// <summary>
/// Youssef's rule (3 Dec 2026, 16:46): a shift opens with the cash the previous shift closed with. Less than that and the
/// drawer does not have it; more than that and the person is opening with money the drawer does not hold.
/// </summary>
public sealed class OpenShiftCashRuleTests
{
    private static readonly Guid Admin = Guid.NewGuid();
    private static readonly Guid Staff = Guid.NewGuid();

    private static async Task<(GHOSTDbContext db, OpenShiftHandler handler)> WorldAsync(decimal? previousClosedWith)
    {
        var db = new GHOSTDbContext(new DbContextOptionsBuilder<GHOSTDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString("N")).Options);
        if (previousClosedWith is { } cash)
        {
            var past = new BusinessDay(new DateOnly(2026, 12, 2));
            var shift = past.OpenShift(Guid.NewGuid(), cash);
            shift.Close(cash, null);
            db.BusinessDays.Add(past);
            await db.SaveChangesAsync();
        }

        var today = new BusinessDay(new DateOnly(2026, 12, 3));
        db.BusinessDays.Add(today);
        await db.SaveChangesAsync();
        var handler = new OpenShiftHandler(new BusinessDayRepository(db), new UnitOfWork(db), null, null, new ShiftRepository(db));
        return (db, handler);
    }

    private static Guid DayId(GHOSTDbContext db, DateOnly date)
        => db.BusinessDays.Single(d => d.BusinessDate == date).Id;

    [Fact]
    public async Task Opening_with_less_than_the_previous_close_is_refused_and_says_what_the_drawer_holds()
    {
        var (db, handler) = await WorldAsync(500m);
        await using var _ = db;

        var result = await handler.HandleAsync(new OpenShiftCommand(DayId(db, new DateOnly(2026, 12, 3)), Staff, 400m));

        Assert.False(result.IsSuccess);
        Assert.Contains("The drawer holds 500.00", result.Error);
        Assert.Empty(db.Shifts.Where(s => s.BusinessDayId == DayId(db, new DateOnly(2026, 12, 3))));
    }

    [Fact]
    public async Task Opening_with_more_than_the_previous_close_is_refused_and_asks_to_recheck_the_drawer()
    {
        var (db, handler) = await WorldAsync(500m);
        await using var _ = db;

        var result = await handler.HandleAsync(new OpenShiftCommand(DayId(db, new DateOnly(2026, 12, 3)), Staff, 600m));

        Assert.False(result.IsSuccess);
        Assert.Contains("The drawer holds less than that", result.Error);
        Assert.Contains("500.00", result.Error);
    }

    [Fact]
    public async Task Opening_with_exactly_the_previous_close_opens_the_shift()
    {
        var (db, handler) = await WorldAsync(500m);
        await using var _ = db;

        var result = await handler.HandleAsync(new OpenShiftCommand(DayId(db, new DateOnly(2026, 12, 3)), Staff, 500m));

        Assert.True(result.IsSuccess, result.Error);
        var shift = db.Shifts.Single(s => s.BusinessDayId == DayId(db, new DateOnly(2026, 12, 3)));
        Assert.Equal(500m, shift.OpeningCash);
    }

    [Fact]
    public async Task The_first_shift_opens_at_zero_because_nothing_has_closed_yet()
    {
        var (db, handler) = await WorldAsync(null);
        await using var _ = db;
        var dayId = DayId(db, new DateOnly(2026, 12, 3));

        var refused = await handler.HandleAsync(new OpenShiftCommand(dayId, Staff, 300m));
        Assert.False(refused.IsSuccess);
        Assert.Contains("The drawer holds less than that", refused.Error);
        Assert.Empty(db.Shifts.Where(s => s.BusinessDayId == dayId));

        var opened = await handler.HandleAsync(new OpenShiftCommand(dayId, Staff, 0m));
        Assert.True(opened.IsSuccess, opened.Error);
        Assert.Equal(0m, db.Shifts.Single(s => s.BusinessDayId == dayId).OpeningCash);
    }
}
