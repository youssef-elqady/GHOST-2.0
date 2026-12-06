using GHOST.Application.BusinessDays.OpenShift;
using GHOST.Domain.Entities;
using GHOST.Infrastructure.Persistence;
using GHOST.Infrastructure.Persistence.Repositories;
using Microsoft.EntityFrameworkCore;

namespace GHOST.Tests.Cash;

/// <summary>
/// Owner, 6 Dec 2026: "لو القفل تم ب 1000 وصاحب المكان الادمن حصل 500 يبقا باقي 500 يبقا الفتح اصبح ب 500 وليس ال 1000
/// ثابت علشان منظلمش اللي فتح الشيفت وندينه ب 500 زيادة". The drawer holds what the last close left minus whatever the
/// owner took out of it afterwards, and that is the number the next shift opens with.
/// </summary>
public sealed class OpeningAfterCollectionTests
{
    private static readonly Guid Admin = Guid.NewGuid();
    private static readonly Guid Staff = Guid.NewGuid();
    private static readonly DateOnly Day = new(2026, 12, 3);

    private static async Task<(GHOSTDbContext db, OpenShiftHandler handler)> WorldAsync(
        decimal closedWith, decimal collectedAfterClose, decimal drawnWhileOpen = 0m)
    {
        var db = new GHOSTDbContext(new DbContextOptionsBuilder<GHOSTDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString("N")).Options);
        var past = new BusinessDay(new DateOnly(2026, 12, 2));
        var shift = past.OpenShift(Guid.NewGuid(), closedWith);
        shift.Close(closedWith, null);
        db.BusinessDays.Add(past);
        await db.SaveChangesAsync();

        if (collectedAfterClose > 0m || drawnWhileOpen > 0m)
        {
            var draw = TreasuryDraw.Create(Admin, collectedAfterClose + drawnWhileOpen, "تحصيل", null);
            if (drawnWhileOpen > 0m) draw.AddPart(shift.Id, drawnWhileOpen, shiftWasOpen: true);
            if (collectedAfterClose > 0m) draw.AddPart(shift.Id, collectedAfterClose, shiftWasOpen: false);
            db.Set<TreasuryDraw>().Add(draw);
            await db.SaveChangesAsync();
        }

        var today = new BusinessDay(Day);
        db.BusinessDays.Add(today);
        await db.SaveChangesAsync();
        return (db, new OpenShiftHandler(new BusinessDayRepository(db), new UnitOfWork(db), null, null, new ShiftRepository(db)));
    }

    private static Guid DayId(GHOSTDbContext db) => db.BusinessDays.Single(d => d.BusinessDate == Day).Id;

    [Fact]
    public async Task A_shift_closed_at_1000_whose_owner_took_500_opens_at_500_with_no_shortage()
    {
        var (db, handler) = await WorldAsync(closedWith: 1000m, collectedAfterClose: 500m);
        await using var _ = db;

        var opened = await handler.HandleAsync(new OpenShiftCommand(DayId(db), Staff, 500m));
        Assert.True(opened.IsSuccess, opened.Error);

        var shift = db.Shifts.Single(s => s.BusinessDayId == DayId(db));
        Assert.Equal(500m, shift.ExpectedCash);
        shift.Close(500m, null);
        Assert.Equal(0m, shift.CashDifference);
    }

    [Fact]
    public async Task The_collected_money_is_no_longer_an_acceptable_opening()
    {
        var (db, handler) = await WorldAsync(closedWith: 1000m, collectedAfterClose: 500m);
        await using var _ = db;

        var result = await handler.HandleAsync(new OpenShiftCommand(DayId(db), Staff, 1000m));

        Assert.False(result.IsSuccess);
        Assert.Contains("500.00", result.Error);
    }

    [Fact]
    public async Task The_pool_counts_only_what_left_the_drawer_after_the_close()
    {
        var (db, _) = await WorldAsync(closedWith: 1000m, collectedAfterClose: 500m, drawnWhileOpen: 300m);
        await using var __ = db;

        var snapshot = await new TreasuryRepository(db).GetLatestClosedShiftCashAsync();

        // The 300 drawn while the shift was open already lowered its expected cash, so it is not taken off again.
        Assert.Equal(1000m, snapshot!.ActualCash);
        Assert.Equal(500m, snapshot.AlreadyCollected);
    }
}
