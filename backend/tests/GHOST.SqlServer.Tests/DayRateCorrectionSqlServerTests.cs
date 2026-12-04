using GHOST.Application.Workers;
using GHOST.Domain.Common;
using GHOST.Domain.Entities;
using GHOST.Infrastructure.Persistence;
using GHOST.Infrastructure.Persistence.Repositories;
using Microsoft.EntityFrameworkCore;

namespace GHOST.SqlServer.Tests;

/// <summary>
/// Review P0-2 on a real SQL Server (CI scratch database only). Correcting the day rate on the day it was entered returned
/// success, wrote a "Worker.DayRateCorrected" audit row, and changed nothing: the read-for-write used AsNoTracking, the
/// handler mutated a detached entity and EF issued no UPDATE. The rate only moves when the tracked row is saved, which is
/// what a real database shows and an in-memory fake cannot.
/// </summary>
public sealed class DayRateCorrectionSqlServerTests : IAsyncLifetime
{
    public Task InitializeAsync() => ScratchDb.EnterAsync();
    public Task DisposeAsync() => ScratchDb.LeaveAsync();

    [ScratchFact]
    public async Task Correcting_todays_rate_stores_the_new_number_instead_of_leaving_the_old_one()
    {
        var (admin, _, _) = await ScratchDb.SeedOpenShiftAsync();
        var now = DateTimeOffset.UtcNow;
        var today = AttendanceHandler.CalendarDay(now);
        var name = "سعر_يوم_" + Guid.NewGuid().ToString("N")[..8];

        Guid workerId;
        await using (var db = ScratchDb.NewContext())
        {
            var worker = Worker.Create(name, admin);
            db.Add(worker);
            await db.SaveChangesAsync();
            workerId = worker.Id;

            var handler = new AttendanceHandler(
                new AttendanceStore(db), new WorkerStore(db), new BusinessDayRepository(db), new StaffNameLookup(db),
                new UnitOfWork(db), new AuditTrail(db));

            // A typo on the day the rate was entered: 700 instead of 70.
            var first = await handler.SetDayRateAsync(workerId, 700m, today.ToString("yyyy-MM-dd"), admin, now);
            Assert.True(first.IsSuccess, first.Error);
            var corrected = await handler.SetDayRateAsync(workerId, 70m, today.ToString("yyyy-MM-dd"), admin, now);
            Assert.True(corrected.IsSuccess, corrected.Error);
        }

        // A brand new context: whatever the handler did, this is what the database holds now.
        await using var read = ScratchDb.NewContext();
        var stored = await read.Set<WorkerDayRate>().Where(r => r.WorkerId == workerId).ToListAsync();
        var row = Assert.Single(stored);
        Assert.Equal(70m, row.DailyRate);
    }
}
