using GHOST.Application.BusinessDays.OpenShift;
using GHOST.Application.Cash;
using GHOST.Domain.Entities;
using GHOST.Infrastructure.Persistence;
using GHOST.Infrastructure.Persistence.Repositories;
using Microsoft.EntityFrameworkCore;

namespace GHOST.SqlServer.Tests;

/// <summary>
/// The number the shift screen shows at opening and the number the open command validates come from one place
/// (<see cref="GHOST.Application.Abstractions.Persistence.IShiftRepository.CashInDrawerNowAsync"/>), proven on a real
/// SQL Server: close a drawer at a counted figure, let the owner collect part of it, and the suggestion is exactly the
/// amount the open rule accepts. Owner, 8 Dec 2026, after the C18 probe could not open a shift the screen had offered.
/// </summary>
public sealed class OpeningSuggestionSqlServerTests : IAsyncLifetime
{
    public Task InitializeAsync() => ScratchDb.EnterAsync();
    public Task DisposeAsync() => ScratchDb.LeaveAsync();

    [ScratchFact]
    public async Task After_a_collection_the_suggestion_is_the_amount_the_open_rule_accepts()
    {
        var (admin, staff, shiftId) = await ScratchDb.SeedOpenShiftAsync(100m);

        // The drawer closes at a counted 500, and the owner takes 200 out of it afterwards: the drawer holds 300 now.
        await using (var db = ScratchDb.NewContext())
        {
            var shift = await db.Shifts.FirstAsync(s => s.Id == shiftId);
            shift.Close(500m, "CI: counted at close");
            var draw = TreasuryDraw.Create(admin, 200m, "CI: collected after the close", null);
            draw.AddPart(shiftId, 200m, shiftWasOpen: false);
            db.Add(draw);
            await db.SaveChangesAsync();
        }

        await using var read = ScratchDb.NewContext();
        var shifts = new ShiftRepository(read);
        var treasury = new TreasuryHandler(shifts, new TreasuryRepository(read), new UnitOfWork(read), new AuditTrail(read), new SqlWriteTransaction(read));

        var suggestion = await treasury.GetExpectedOpeningAsync();

        var dayId = await read.Shifts.Where(s => s.Id == shiftId).Select(s => s.BusinessDayId).FirstAsync();
        var open = new OpenShiftHandler(new BusinessDayRepository(read), new UnitOfWork(read), new AuditTrail(read), null, shifts);

        // The suggestion is what the drawer really holds, not the pool's answer of 0 once nothing is left uncollected.
        Assert.Equal(300m, suggestion);

        // One piastre under the suggestion is refused, and the refusal names the same figure the screen showed.
        var less = await open.HandleAsync(new OpenShiftCommand(dayId, staff, suggestion!.Value - 0.01m));
        Assert.False(less.IsSuccess);
        Assert.Contains("The drawer holds 300.00", less.Error);

        // The figure the screen showed is accepted, and the shift records exactly it.
        var exact = await open.HandleAsync(new OpenShiftCommand(dayId, staff, suggestion.Value));
        Assert.True(exact.IsSuccess, exact.Error);
        var opened = await shifts.GetAsync(exact.Value);
        Assert.Equal(300m, opened!.OpeningCash);
    }

    [ScratchFact]
    public async Task A_drawer_that_never_closed_offers_zero_and_accepts_zero()
    {
        var (_, staff, shiftId) = await ScratchDb.SeedOpenShiftAsync(100m);

        // Close it at 0 (an empty drawer), so the next opening is measured against a real zero rather than a missing row.
        await using (var db = ScratchDb.NewContext())
        {
            var shift = await db.Shifts.FirstAsync(s => s.Id == shiftId);
            shift.Close(0m, "CI: counted empty");
            await db.SaveChangesAsync();
        }

        await using var read = ScratchDb.NewContext();
        var shifts = new ShiftRepository(read);
        var treasury = new TreasuryHandler(shifts, new TreasuryRepository(read), new UnitOfWork(read), new AuditTrail(read), new SqlWriteTransaction(read));
        var suggestion = await treasury.GetExpectedOpeningAsync();
        var dayId = await read.Shifts.Where(s => s.Id == shiftId).Select(s => s.BusinessDayId).FirstAsync();
        var open = new OpenShiftHandler(new BusinessDayRepository(read), new UnitOfWork(read), new AuditTrail(read), null, shifts);

        Assert.Equal(0m, suggestion);
        var accepted = await open.HandleAsync(new OpenShiftCommand(dayId, staff, suggestion!.Value));
        Assert.True(accepted.IsSuccess, accepted.Error);
    }
}
