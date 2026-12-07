using GHOST.Domain.Common;
using GHOST.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace GHOST.SqlServer.Tests;

/// <summary>
/// The day rate's end date on a real SQL Server (owner, 7 Dec 2026: a rate with no end stood for every day after it, so a
/// salary set afterwards was never paid). What this proves that the in-memory tests cannot: the column exists, a real query
/// writes it and a real query reads it back, and a rate that ended is not in force the day after it ended.
/// </summary>
public sealed class DayRateSqlServerTests : IAsyncLifetime
{
    private readonly Xunit.Abstractions.ITestOutputHelper _output;
    public DayRateSqlServerTests(Xunit.Abstractions.ITestOutputHelper output) => _output = output;
    public Task InitializeAsync() => ScratchDb.EnterAsync();
    public Task DisposeAsync() => ScratchDb.LeaveAsync();

    [ScratchFact]
    public async Task A_day_rate_ended_on_a_date_is_not_in_force_the_day_after_it()
    {
        var admin = await ScratchDb.SeedUserAsync("dra");
        var worker = Worker.Create("محمود صبري", admin);
        var start = new DateOnly(2026, 10, 1);
        var lastDay = new DateOnly(2026, 10, 31);

        await using (var seed = ScratchDb.NewContext())
        {
            seed.Workers.Add(worker);
            seed.WorkerDayRates.Add(WorkerDayRate.Set(worker.Id, 70m, start, admin));
            await seed.SaveChangesAsync();
        }

        await using (var ending = ScratchDb.NewContext())
        {
            var rate = await ending.WorkerDayRates.SingleAsync(r => r.WorkerId == worker.Id);
            rate.End(lastDay, admin);
            await ending.SaveChangesAsync();
        }

        await using var check = ScratchDb.NewContext();
        var saved = await check.WorkerDayRates.AsNoTracking().SingleAsync(r => r.WorkerId == worker.Id);
        _output.WriteLine("ends on: " + (saved.EndsOn?.ToString("yyyy-MM-dd") ?? "none"));

        Assert.Equal(lastDay, saved.EndsOn);
        var rates = await check.WorkerDayRates.AsNoTracking().ToListAsync();
        Assert.Equal(70m, WorkerPay.RateOn(rates, worker.Id, lastDay));
        // If the end date were ignored when the row is read back, this reads 70 instead of null: that is the failure.
        Assert.Null(WorkerPay.RateOn(rates, worker.Id, lastDay.AddDays(1)));
        Assert.Null(WorkerPay.RateOn(rates, worker.Id, new DateOnly(2026, 11, 30)));
    }
}
