using GHOST.Application.Expenses;
using GHOST.Application.Workers;
using GHOST.Domain.Entities;
using GHOST.Domain.Enums;

namespace GHOST.Tests.Workers;

/// <summary>
/// The wage, the days and the month balance. A wage starts on a date and never rewrites the date it already covers; a day
/// count is one row per month; and a person put on a day rate keeps the salary for the part of the month before the rate
/// started, whether that part is measured in the admin's days (a helper) or in the cashier's open hours (an account).
/// </summary>
public sealed class WorkerWageAndBalanceTests
{
    private static readonly Guid Admin = Guid.NewGuid();
    private static readonly Guid Account = Guid.NewGuid();
    private static readonly DateOnly MonthStart = new(2026, 12, 1);
    private static readonly DateTimeOffset Noon = new(2026, 12, 20, 12, 0, 0, TimeSpan.FromHours(2));

    // ---------------------------------------------------------------- the wage

    [Fact]
    public async Task A_wage_cannot_be_dated_inside_a_month_whose_salary_was_already_paid()
    {
        // The hole: a wage dated back into a settled month recomputes what that month was worth after the owner paid it.
        var store = new FakeWorkerStore();
        var expenses = new FakeExpenses();
        var handler = new WorkersHandler(store, new FakeShiftRepository(), new CountingUnitOfWork(), new RecordingAudit(),
            new FakeAttendance(), expenses);
        var worker = Worker.Create("محمد روبي", Admin, Account);
        store.Workers.Add(worker);
        expenses.SalaryRows[Account] = new SalaryRow(Account, null, "محمد روبي", 3000m, 3000m, 3000m, 0m, 0m);

        var result = await handler.SetWageAsync(worker.Id, 5000m, "2026-12-01", Admin);

        Assert.False(result.IsSuccess);
        Assert.Contains("already been paid", result.Error);
        Assert.Empty(store.Wages); // nothing was written: the settled month keeps the wage it was paid on
    }

    [Fact]
    public async Task A_wage_is_stored_from_the_date_the_admin_gave()
    {
        var store = new FakeWorkerStore();
        var uow = new CountingUnitOfWork();
        var audit = new RecordingAudit();
        var handler = new WorkersHandler(store, new FakeShiftRepository(), uow, audit, new FakeAttendance(), new FakeExpenses());
        var worker = Worker.Create("محمود صبري", Admin);
        store.Workers.Add(worker);

        var result = await handler.SetWageAsync(worker.Id, 3000m, "2026-12-01", Admin);

        Assert.True(result.IsSuccess, result.Error);
        var wage = Assert.Single(store.Wages);
        Assert.Equal(3000m, wage.MonthlySalary);
        Assert.Equal(MonthStart, wage.EffectiveFrom);
        Assert.Equal(Admin, wage.CreatedById);
        Assert.Equal(1, uow.Saves);
        Assert.True(audit.Has("Worker.WageSet"));
    }

    [Fact]
    public async Task A_negative_wage_is_refused_and_nothing_is_stored()
    {
        var (handler, store, uow) = Setup();

        var result = await handler.SetWageAsync(store.Workers[0].Id, -1m, "2026-12-01", Admin);

        Assert.False(result.IsSuccess);
        Assert.Equal("The monthly salary must be zero or more with at most two decimal places.", result.Error);
        Assert.Empty(store.Wages);
        Assert.Equal(0, uow.Saves);
    }

    [Fact]
    public async Task A_wage_with_more_than_two_decimals_is_refused()
    {
        // Money is stored with two decimals, so a third one would be rounded away silently by the column.
        var (handler, store, _) = Setup();

        var result = await handler.SetWageAsync(store.Workers[0].Id, 3000.005m, "2026-12-01", Admin);

        Assert.False(result.IsSuccess);
        Assert.Empty(store.Wages);
    }

    [Fact]
    public async Task Zero_is_a_wage_the_admin_can_set()
    {
        // A person moved to a day rate keeps a wage row at zero: the wage is not deleted, it stops paying a month.
        var (handler, store, _) = Setup();

        var result = await handler.SetWageAsync(store.Workers[0].Id, 0m, "2026-12-01", Admin);

        Assert.True(result.IsSuccess, result.Error);
        Assert.Equal(0m, Assert.Single(store.Wages).MonthlySalary);
    }

    [Fact]
    public async Task A_wage_date_that_is_not_a_date_is_refused()
    {
        var (handler, store, _) = Setup();

        foreach (var date in new[] { "2026-13-01", "01/12/2026", "2026-12-1", null, "  " })
        {
            var result = await handler.SetWageAsync(store.Workers[0].Id, 3000m, date, Admin);
            Assert.False(result.IsSuccess, date);
            Assert.Equal("The date must look like 2026-12-01.", result.Error);
        }
        Assert.Empty(store.Wages);
    }

    [Fact]
    public async Task A_second_wage_on_a_date_that_already_has_one_is_refused()
    {
        // History is never rewritten: the date that already starts a wage is not available a second time, so the figure a
        // closed month was paid on cannot be replaced by another one on the same day.
        var (handler, store, _) = Setup();
        var worker = store.Workers[0];
        Assert.True((await handler.SetWageAsync(worker.Id, 3000m, "2026-12-01", Admin)).IsSuccess);

        var result = await handler.SetWageAsync(worker.Id, 5000m, "2026-12-01", Admin);

        Assert.False(result.IsSuccess);
        Assert.Equal("A wage already starts on that date. Pick a later date; history is never rewritten.", result.Error);
        Assert.Equal(3000m, Assert.Single(store.Wages).MonthlySalary);
    }

    [Fact]
    public async Task A_wage_for_a_person_who_is_not_there_is_refused()
    {
        var (handler, store, uow) = Setup();

        var result = await handler.SetWageAsync(Guid.NewGuid(), 3000m, "2026-12-01", Admin);

        Assert.False(result.IsSuccess);
        Assert.Equal("Worker was not found.", result.Error);
        Assert.Equal(0, uow.Saves);
    }

    // ---------------------------------------------------------------- the days

    [Fact]
    public async Task Days_are_one_row_per_month_and_the_second_entry_replaces_the_first()
    {
        var (handler, store, uow) = Setup();
        var worker = store.Workers[0];

        Assert.True((await handler.SetDaysAsync(worker.Id, "2026-12", 10m, Admin)).IsSuccess);
        Assert.True((await handler.SetDaysAsync(worker.Id, "2026-12", 12m, Admin)).IsSuccess);

        var row = Assert.Single(store.Days);
        Assert.Equal(12m, row.DaysWorked);
        Assert.Equal(MonthStart, row.Month);
        Assert.Equal(2, uow.Saves);
    }

    [Fact]
    public async Task Days_that_a_month_cannot_hold_are_refused()
    {
        var (handler, store, _) = Setup();

        foreach (var days in new[] { 32m, -1m, 1.25m })
        {
            var result = await handler.SetDaysAsync(store.Workers[0].Id, "2026-12", days, Admin);
            Assert.False(result.IsSuccess, days.ToString());
            Assert.Equal("Days worked must be between 0 and 31 (half days allowed).", result.Error);
        }
        Assert.Empty(store.Days);
    }

    [Fact]
    public async Task A_days_month_that_is_not_a_month_is_refused()
    {
        var (handler, store, _) = Setup();

        foreach (var month in new[] { "2026-13", "December", null, "  " })
        {
            var result = await handler.SetDaysAsync(store.Workers[0].Id, month, 10m, Admin);
            Assert.False(result.IsSuccess, month);
            Assert.Equal("The month must look like 2026-12.", result.Error);
        }
        Assert.Empty(store.Days);
    }

    [Fact]
    public async Task The_days_the_admin_entered_are_what_the_month_pays_for_a_helper()
    {
        var (handler, store, _) = Setup();
        var worker = store.Workers[0];
        store.Wages.Add(WorkerWage.Set(worker.Id, 3000m, MonthStart, Admin));
        Assert.True((await handler.SetDaysAsync(worker.Id, "2026-12", 12m, Admin)).IsSuccess);

        var row = (await handler.BalancesAsync("2026-12", Noon)).Value!.Single(r => r.WorkerId == worker.Id);

        Assert.Equal(12m, row.Shifts);
        Assert.False(row.ShiftsFromCashier);
        Assert.Equal(1200m, row.Earned); // 3000 x 12 / 30
        Assert.Equal(1200m, row.Balance);
    }

    // ---------------------------------------------------------------- the month a day rate starts in

    [Fact]
    public async Task The_balance_refuses_a_month_that_is_not_a_month()
    {
        var (handler, _, _) = Setup();

        foreach (var month in new[] { "2026-13", "December", "2026-1" })
        {
            var result = await handler.BalancesAsync(month, Noon);
            Assert.False(result.IsSuccess, month);
            Assert.Equal("The month must look like 2026-12.", result.Error);
        }
    }

    [Fact]
    public async Task The_balance_with_no_month_opens_on_the_venue_day()
    {
        // 23:30 UTC on 31 December is 1 January in Cairo: the page opens on January, not December.
        var store = new FakeWorkerStore();
        var handler = new WorkersHandler(store, new FakeShiftRepository(), new CountingUnitOfWork(), new RecordingAudit(), new FakeAttendance(), new FakeExpenses());
        var worker = Worker.Create("محمود صبري", Admin);
        store.Workers.Add(worker);
        store.Wages.Add(WorkerWage.Set(worker.Id, 3000m, new DateOnly(2027, 1, 1), Admin));
        Assert.True((await handler.SetDaysAsync(worker.Id, "2027-01", 15m, Admin)).IsSuccess);

        var row = (await handler.BalancesAsync(null, new DateTimeOffset(2026, 12, 31, 23, 30, 0, TimeSpan.Zero))).Value!
            .Single(r => r.WorkerId == worker.Id);

        Assert.Equal(1500m, row.Earned); // 3000 x 15 / 30, paid for January
    }

    [Fact]
    public async Task A_reversal_puts_the_money_back_on_the_month_balance()
    {
        // The two halves meet: 100 taken out of the drawer leaves the balance at 2,900, the admin reverses it, and the same
        // month reads 3,000 again - with the withdrawal still on record as reversed.
        var world = WorkerTestWorld.New();
        await world.OpenShiftAsync(new DateOnly(2026, 12, 6), Account, 500m);
        var worker = await world.AddWorkerAsync("محمود صبري");
        var (month, now) = ThisMonth();
        var first = DateOnly.ParseExact(month + "-01", "yyyy-MM-dd");
        Assert.True((await world.Handler.SetWageAsync(worker.Id, 3000m, first.ToString("yyyy-MM-dd"), Admin)).IsSuccess);
        Assert.True((await world.Handler.SetDaysAsync(worker.Id, month, 30m, Admin)).IsSuccess);
        var recorded = await world.Handler.RecordWithdrawalAsync(new RecordWorkerWithdrawalCommand(worker.Id, 100m, Account, null, null));
        Assert.True(recorded.IsSuccess, recorded.Error);

        var taken = (await world.Handler.BalancesAsync(month, now)).Value!.Single(r => r.WorkerId == worker.Id);
        Assert.Equal(3000m, taken.Earned);
        Assert.Equal(100m, taken.Withdrawn);
        Assert.Equal(2900m, taken.Balance);

        Assert.True((await world.Handler.ReverseWithdrawalAsync(recorded.Value!.Id, "المبلغ غلط", Admin)).IsSuccess);

        var given = (await world.Handler.BalancesAsync(month, now)).Value!.Single(r => r.WorkerId == worker.Id);
        Assert.Equal(3000m, given.Earned);
        Assert.Equal(0m, given.Withdrawn);
        Assert.Equal(3000m, given.Balance);
    }

    // ---------------------------------------------------------------- helpers

    private static (WorkersHandler Handler, FakeWorkerStore Store, CountingUnitOfWork Uow) Setup()
    {
        var store = new FakeWorkerStore();
        var uow = new CountingUnitOfWork();
        var handler = new WorkersHandler(store, new FakeShiftRepository(), uow, new RecordingAudit(), new FakeAttendance(), new FakeExpenses());
        store.Workers.Add(Worker.Create("محمود صبري", Admin));
        return (handler, store, uow);
    }

    /// <summary>The month the shop is living in right now, and a moment inside it.</summary>
    private static (string Month, DateTimeOffset Now) ThisMonth()
    {
        var now = DateTimeOffset.UtcNow;
        var local = TimeZoneInfo.ConvertTime(now, GHOST.Application.Common.VenueClock.Zone);
        return ($"{local.Year:D4}-{local.Month:D2}", now);
    }
}
