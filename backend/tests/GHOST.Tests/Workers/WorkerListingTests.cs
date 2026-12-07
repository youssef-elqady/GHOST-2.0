using GHOST.Application.Common;
using GHOST.Application.Workers;
using GHOST.Domain.Entities;
using GHOST.Infrastructure.Identity;
using Microsoft.EntityFrameworkCore;

namespace GHOST.Tests.Workers;

/// <summary>
/// What each screen is allowed to list. The staff card shows the caller's own entries in the caller's open shift and
/// nothing else; the admin ledger shows one person's month, on the venue calendar, so the month on screen is the month
/// the shop lived.
/// </summary>
public sealed class WorkerListingTests
{
    private static readonly Guid Admin = Guid.NewGuid();
    private static readonly Guid Cashier = Guid.NewGuid();
    private static readonly Guid Other = Guid.NewGuid();
    private static readonly DateOnly Day = new(2026, 12, 6);
    private static readonly DateTimeOffset Noon = new(2026, 12, 20, 12, 0, 0, TimeSpan.FromHours(2));

    // ---------------------------------------------------------------- the staff card: my own entries only

    [Fact]
    public async Task The_staff_list_shows_only_the_callers_own_entries_in_the_callers_own_shift()
    {
        // Two cashiers, one drawer each, one person each. Each sees only what they took out of their own drawer: the
        // staff card is not a window on the other person's drawer or on other people's money.
        var world = WorkerTestWorld.New();
        await world.OpenShiftAsync(Day, Cashier, 500m);
        await world.OpenShiftAsync(Day, Other, 300m);
        var mahmoud = await world.AddWorkerAsync("محمود صبري");
        var saly = await world.AddWorkerAsync("سالي");
        Assert.True((await world.Handler.RecordWithdrawalAsync(new RecordWorkerWithdrawalCommand(mahmoud.Id, 100m, Cashier, "سلفة", null))).IsSuccess);
        Assert.True((await world.Handler.RecordWithdrawalAsync(new RecordWorkerWithdrawalCommand(saly.Id, 40m, Other, null, null))).IsSuccess);

        var mine = await world.Handler.ListMineAsync(Cashier);

        var row = Assert.Single(mine);
        Assert.Equal("محمود صبري", row.WorkerName);
        Assert.Equal(100m, row.Amount);
        Assert.Equal("سلفة", row.Note);
    }

    [Fact]
    public async Task The_staff_list_keeps_every_entry_the_caller_made_in_that_shift()
    {
        var world = WorkerTestWorld.New();
        await world.OpenShiftAsync(Day, Cashier, 500m);
        var mahmoud = await world.AddWorkerAsync("محمود صبري");
        var saly = await world.AddWorkerAsync("سالي");
        await world.Handler.RecordWithdrawalAsync(new RecordWorkerWithdrawalCommand(mahmoud.Id, 100m, Cashier, null, null));
        await world.Handler.RecordWithdrawalAsync(new RecordWorkerWithdrawalCommand(saly.Id, 25m, Cashier, null, null));

        var mine = await world.Handler.ListMineAsync(Cashier);

        Assert.Equal(2, mine.Count);
        Assert.Equal(new[] { 25m, 100m }, mine.Select(r => r.Amount).OrderBy(a => a).ToArray());
        Assert.Equal(new[] { "سالي", "محمود صبري" }, mine.Select(r => r.WorkerName).OrderBy(n => n).ToArray());
    }

    [Fact]
    public async Task The_staff_list_drops_an_entry_the_admin_reversed()
    {
        // A reversed withdrawal is no longer money the person took, so it must not sit on the staff card as if it were.
        var world = WorkerTestWorld.New();
        var shift = await world.OpenShiftAsync(Day, Cashier, 500m);
        var mahmoud = await world.AddWorkerAsync("محمود صبري");
        var recorded = await world.Handler.RecordWithdrawalAsync(new RecordWorkerWithdrawalCommand(mahmoud.Id, 100m, Cashier, null, null));
        Assert.True((await world.Handler.ReverseWithdrawalAsync(recorded.Value!.Id, "المبلغ غلط", Admin)).IsSuccess);

        Assert.Empty(await world.Handler.ListMineAsync(Cashier));
        Assert.Equal(500m, await world.ExpectedCashAsync(shift.Id));
    }

    [Fact]
    public async Task The_staff_list_is_empty_without_an_open_shift_of_the_caller()
    {
        var world = WorkerTestWorld.New();
        await world.OpenShiftAsync(Day, Other, 500m);

        Assert.Empty(await world.Handler.ListMineAsync(Cashier));
    }

    [Fact]
    public async Task The_staff_list_is_empty_rather_than_guessing_when_the_caller_has_two_shifts_open()
    {
        // One shift records one drawer. With two open the card cannot say which drawer the entries belong to, so it shows
        // nothing instead of showing another shift's money.
        var world = WorkerTestWorld.New();
        await world.OpenShiftAsync(Day, Cashier, 500m);
        var mahmoud = await world.AddWorkerAsync("محمود صبري");
        Assert.True((await world.Handler.RecordWithdrawalAsync(new RecordWorkerWithdrawalCommand(mahmoud.Id, 100m, Cashier, null, null))).IsSuccess);
        await world.OpenShiftAsync(Day.AddDays(1), Cashier, 200m);

        Assert.Empty(await world.Handler.ListMineAsync(Cashier));
    }

    [Fact]
    public void The_staff_list_carries_no_wage_balance_or_other_persons_data()
    {
        // What a staff screen can read is the shape of this record. A wage, a balance or a salary added to it would be
        // handed to every cashier with the card, so the shape itself is pinned here.
        var names = typeof(MyWorkerWithdrawalDto).GetProperties().Select(p => p.Name).OrderBy(n => n).ToArray();

        Assert.Equal(new[] { "Amount", "CreatedAt", "Id", "Note", "WorkerName" }, names);
    }

    // ---------------------------------------------------------------- the admin ledger: one person, one month

    [Fact]
    public async Task The_admin_ledger_asks_for_the_month_on_the_venue_calendar()
    {
        // December in Cairo starts at 22:00 UTC on 30 November. Asking for a UTC month would put the first two hours of
        // the shop's December into November and drop them from the page.
        var store = new FakeWorkerStore();
        var handler = Handler(store);
        var worker = await AddWorker(store);

        Assert.True((await handler.ListForWorkerAsync(worker.Id, "2026-12", Noon)).IsSuccess);

        var range = store.LastLedgerRange!.Value;
        Assert.Equal(new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.FromHours(2)), range.From);
        Assert.Equal(new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.FromHours(2)), range.To);
        Assert.Equal(worker.Id, store.LastLedgerWorkerId);
    }

    [Fact]
    public async Task The_admin_ledger_with_no_month_asks_for_the_venue_day_of_now()
    {
        // 23:30 UTC on 31 December is already 1 January in Cairo, so the page opens on January.
        var store = new FakeWorkerStore();
        var handler = Handler(store);
        var worker = await AddWorker(store);

        Assert.True((await handler.ListForWorkerAsync(worker.Id, null, new DateTimeOffset(2026, 12, 31, 23, 30, 0, TimeSpan.Zero))).IsSuccess);

        var range = store.LastLedgerRange!.Value;
        Assert.Equal(new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.FromHours(2)), range.From);
        Assert.Equal(new DateTimeOffset(2027, 2, 1, 0, 0, 0, TimeSpan.FromHours(2)), range.To);
    }

    [Fact]
    public async Task The_admin_ledger_shows_only_the_rows_inside_the_month_it_asked_for()
    {
        var store = new FakeWorkerStore();
        var handler = Handler(store);
        var worker = await AddWorker(store);
        store.LedgerRows.Add(new WorkerWithdrawalRowDto(Guid.NewGuid(), 100m, null, null,
            new DateTimeOffset(2026, 12, 5, 20, 0, 0, TimeSpan.FromHours(2)), "محمد روبي", false, false));
        store.LedgerRows.Add(new WorkerWithdrawalRowDto(Guid.NewGuid(), 70m, null, null,
            new DateTimeOffset(2026, 11, 30, 23, 0, 0, TimeSpan.FromHours(2)), "محمد روبي", false, false));

        var rows = (await handler.ListForWorkerAsync(worker.Id, "2026-12", Noon)).Value!;

        var row = Assert.Single(rows);
        Assert.Equal(100m, row.Amount);
    }

    [Fact]
    public async Task The_admin_ledger_refuses_a_month_that_is_not_a_month()
    {
        var store = new FakeWorkerStore();
        var handler = Handler(store);
        var worker = await AddWorker(store);

        foreach (var month in new[] { "2026-13", "December", "2026-1", "2026/12" })
        {
            var result = await handler.ListForWorkerAsync(worker.Id, month, Noon);
            Assert.False(result.IsSuccess, month);
            Assert.Equal("The month must look like 2026-12.", result.Error);
        }
        Assert.Null(store.LastLedgerRange);
    }

    [Fact]
    public async Task The_admin_ledger_refuses_a_person_who_is_not_there()
    {
        var store = new FakeWorkerStore();
        var handler = Handler(store);

        var result = await handler.ListForWorkerAsync(Guid.NewGuid(), "2026-12", Noon);

        Assert.False(result.IsSuccess);
        Assert.Equal("Worker was not found.", result.Error);
        Assert.Null(store.LastLedgerRange);
    }

    [Fact]
    public async Task The_admin_ledger_of_a_month_shows_that_persons_rows_and_no_other_persons()
    {
        var world = WorkerTestWorld.New();
        await world.OpenShiftAsync(Day, Cashier, 500m);
        await world.AddUserAsync(Cashier, "محمد روبي");
        var mahmoud = await world.AddWorkerAsync("محمود صبري");
        var saly = await world.AddWorkerAsync("سالي");
        await world.Handler.RecordWithdrawalAsync(new RecordWorkerWithdrawalCommand(mahmoud.Id, 100m, Cashier, "سلفة", null));
        await world.Handler.RecordWithdrawalAsync(new RecordWorkerWithdrawalCommand(saly.Id, 40m, Cashier, null, null));
        var (month, now) = ThisMonth();

        var rows = (await world.Handler.ListForWorkerAsync(mahmoud.Id, month, now)).Value!;

        var row = Assert.Single(rows);
        Assert.Equal(100m, row.Amount);
        Assert.Equal("محمد روبي", row.CashierName);
        Assert.False(row.IsReversal);
        Assert.False(row.IsReversed);
    }

    [Fact]
    public async Task The_admin_ledger_of_another_month_shows_nothing()
    {
        var world = WorkerTestWorld.New();
        await world.OpenShiftAsync(Day, Cashier, 500m);
        var mahmoud = await world.AddWorkerAsync("محمود صبري");
        await world.Handler.RecordWithdrawalAsync(new RecordWorkerWithdrawalCommand(mahmoud.Id, 100m, Cashier, null, null));
        var (month, now) = ThisMonth();
        var lastMonth = new DateOnly(int.Parse(month[..4]), int.Parse(month[5..]), 1).AddMonths(-1).ToString("yyyy-MM");

        Assert.Empty((await world.Handler.ListForWorkerAsync(mahmoud.Id, lastMonth, now)).Value!);
    }

    [Fact]
    public async Task The_admin_ledger_shows_a_reversal_next_to_the_entry_it_undoes()
    {
        // The page has to add up to the balance: the original is flagged as reversed and the reversal row is there with
        // its reason, so 100 - 100 reads as zero on screen.
        var world = WorkerTestWorld.New();
        await world.OpenShiftAsync(Day, Cashier, 500m);
        var mahmoud = await world.AddWorkerAsync("محمود صبري");
        var recorded = await world.Handler.RecordWithdrawalAsync(new RecordWorkerWithdrawalCommand(mahmoud.Id, 100m, Cashier, null, null));
        Assert.True((await world.Handler.ReverseWithdrawalAsync(recorded.Value!.Id, "المبلغ غلط", Admin)).IsSuccess);
        var (month, now) = ThisMonth();

        var rows = (await world.Handler.ListForWorkerAsync(mahmoud.Id, month, now)).Value!;

        Assert.Equal(2, rows.Count);
        var original = Assert.Single(rows, r => r.Id == recorded.Value!.Id);
        Assert.True(original.IsReversed);
        Assert.False(original.IsReversal);
        var reversal = Assert.Single(rows, r => r.IsReversal);
        Assert.Equal(100m, reversal.Amount);
        Assert.Equal("المبلغ غلط", reversal.Reason);
        Assert.Equal(0m, rows.Sum(r => r.IsReversal ? -r.Amount : r.Amount));
    }

    // ---------------------------------------------------------------- helpers

    private static WorkersHandler Handler(FakeWorkerStore store)
        => new(store, new FakeShiftRepository(), new CountingUnitOfWork(), new RecordingAudit(), new FakeAttendance(), new FakeExpenses());

    private static async Task<Worker> AddWorker(FakeWorkerStore store)
    {
        var worker = Worker.Create("محمود صبري", Admin);
        store.Workers.Add(worker);
        await Task.CompletedTask;
        return worker;
    }

    /// <summary>The month the shop is living in right now, and a moment inside it.</summary>
    private static (string Month, DateTimeOffset Now) ThisMonth()
    {
        var now = DateTimeOffset.UtcNow;
        var local = TimeZoneInfo.ConvertTime(now, VenueClock.Zone);
        return ($"{local.Year:D4}-{local.Month:D2}", now);
    }
}
