using GHOST.Application.Debts;
using GHOST.Domain.Entities;
using GHOST.Infrastructure.Persistence;
using GHOST.Infrastructure.Persistence.Repositories;
using Microsoft.EntityFrameworkCore;

namespace GHOST.Tests.Debts;

/// <summary>
/// Paying a person, not a row (owner, 3 Dec 23:36): the amount clears the oldest source first, each slice is a normal
/// payment on that source, and the answer still shows a source that was paid in full.
/// </summary>
public sealed class PeopleDebtPaymentTests
{
    private static readonly Guid Admin = Guid.NewGuid();

    private static DbContextOptions<GHOSTDbContext> NewDatabase()
        => new DbContextOptionsBuilder<GHOSTDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString("N")).Options;

    private static PeopleDebtPaymentHandler Handler(GHOSTDbContext db) => new(
        new PeopleDebtQueries(db),
        new DebtsHandler(new DebtStore(db), new ShiftRepository(db), new UnitOfWork(db), new AuditTrail(db)),
        new ManualDebtsHandler(new ManualDebtRepository(db), new ShiftRepository(db), new UnitOfWork(db), new AuditTrail(db)));

    private static async Task<string> Setup(GHOSTDbContext db)
    {
        var customer = Customer.Create("رضا", null, Admin);
        await db.Customers.AddAsync(customer);
        var day = new BusinessDay(new DateOnly(2026, 12, 3));
        day.OpenShift(Admin, 500m);
        await db.BusinessDays.AddAsync(day);
        var older = ManualDebt.Create("رضا", customer.Id, null, 25m, "عجز شيفت", Admin);
        await db.Set<ManualDebt>().AddAsync(older);
        await db.SaveChangesAsync();
        await Task.Delay(10);
        await db.Set<ManualDebt>().AddAsync(ManualDebt.Create("رضا", customer.Id, null, 100m, "دين يدوي", Admin));
        await db.SaveChangesAsync();
        return $"customer:{customer.Id}";
    }

    [Fact]
    public async Task A_payment_clears_the_oldest_source_first_and_still_shows_it_paid()
    {
        var options = NewDatabase();
        await using var db = new GHOSTDbContext(options);
        var key = await Setup(db);

        var result = await Handler(db).PayAsync(new PayPersonDebtCommand(key, 30m, Admin, "سداد", "pay-1"));

        Assert.True(result.IsSuccess, result.Error);
        Assert.Equal(95m, result.Value!.Remaining);
        var shiftSource = result.Value.Sources.Single(s => s.Label == "عجز شيفت");
        Assert.Equal(25m, shiftSource.Paid);
        Assert.Equal(0m, shiftSource.Remaining);
        var manualSource = result.Value.Sources.Single(s => s.Label == "دين يدوي");
        Assert.Equal(5m, manualSource.Paid);
        Assert.Equal(95m, manualSource.Remaining);

        await using var verify = new GHOSTDbContext(options);
        var settlements = await verify.Set<ManualDebtSettlement>().ToListAsync();
        Assert.Equal(2, settlements.Count);
        Assert.Equal(30m, settlements.Sum(s => s.Amount));
        Assert.Equal(530m, (await verify.Shifts.SingleAsync()).ExpectedCash);
        Assert.Equal(95m, (await new PeopleDebtQueries(verify).ListAsync(null)).Single().Remaining);
    }

    [Fact]
    public async Task A_payment_bigger_than_the_person_total_is_refused_and_nothing_moves()
    {
        var options = NewDatabase();
        await using var db = new GHOSTDbContext(options);
        var key = await Setup(db);

        var result = await Handler(db).PayAsync(new PayPersonDebtCommand(key, 200m, Admin, null, "pay-too-much"));

        Assert.False(result.IsSuccess);
        Assert.Contains("more than the remaining", result.Error);
        await using var verify = new GHOSTDbContext(options);
        Assert.Empty(await verify.Set<ManualDebtSettlement>().ToListAsync());
        Assert.Equal(500m, (await verify.Shifts.SingleAsync()).ExpectedCash);
    }

    [Fact]
    public async Task Paying_the_whole_total_closes_every_source()
    {
        var options = NewDatabase();
        await using var db = new GHOSTDbContext(options);
        var key = await Setup(db);

        var result = await Handler(db).PayAsync(new PayPersonDebtCommand(key, 125m, Admin, null, "pay-all"));

        Assert.True(result.IsSuccess, result.Error);
        Assert.Equal(0m, result.Value!.Remaining);
        Assert.All(result.Value.Sources, s => Assert.Equal(0m, s.Remaining));
        await using var verify = new GHOSTDbContext(options);
        Assert.Empty(await new PeopleDebtQueries(verify).ListAsync(null));
    }

    [Fact]
    public async Task The_same_key_sent_twice_does_not_take_the_money_twice()
    {
        var options = NewDatabase();
        await using var db = new GHOSTDbContext(options);
        var key = await Setup(db);
        var first = await Handler(db).PayAsync(new PayPersonDebtCommand(key, 30m, Admin, null, "pay-twice"));
        Assert.True(first.IsSuccess, first.Error);

        await Handler(db).PayAsync(new PayPersonDebtCommand(key, 30m, Admin, null, "pay-twice"));

        await using var verify = new GHOSTDbContext(options);
        Assert.Equal(30m, (await verify.Set<ManualDebtSettlement>().ToListAsync()).Sum(s => s.Amount));
        Assert.Equal(530m, (await verify.Shifts.SingleAsync()).ExpectedCash);
        Assert.Equal(95m, (await new PeopleDebtQueries(verify).ListAsync(null)).Single().Remaining);
    }

    [Fact]
    public async Task A_key_at_the_full_64_characters_still_pays_and_does_not_take_it_twice()
    {
        var options = NewDatabase();
        await using var db = new GHOSTDbContext(options);
        var key = await Setup(db);
        var longKey = new string('k', 64);

        var first = await Handler(db).PayAsync(new PayPersonDebtCommand(key, 30m, Admin, null, longKey));
        Assert.True(first.IsSuccess, first.Error);

        var second = await Handler(db).PayAsync(new PayPersonDebtCommand(key, 30m, Admin, null, longKey));
        Assert.True(second.IsSuccess, second.Error);
        Assert.True(second.Value!.Replay);
        Assert.Equal(95m, second.Value.Remaining);

        await using var verify = new GHOSTDbContext(options);
        Assert.Equal(30m, (await verify.Set<ManualDebtSettlement>().ToListAsync()).Sum(s => s.Amount));
        Assert.Equal(530m, (await verify.Shifts.SingleAsync()).ExpectedCash);
    }

    [Fact]
    public async Task A_payment_based_on_a_balance_another_window_changed_is_refused()
    {
        var options = NewDatabase();
        await using var db = new GHOSTDbContext(options);
        var key = await Setup(db);

        // This window still shows 125; another window already collected 30, so the balance is 95.
        var other = await Handler(db).PayAsync(new PayPersonDebtCommand(key, 30m, Admin, null, "pay-window-1"));
        Assert.True(other.IsSuccess, other.Error);

        var stale = await Handler(db).PayAsync(new PayPersonDebtCommand(key, 30m, Admin, null, "pay-window-2", ExpectedRemaining: 125m));
        Assert.False(stale.IsSuccess);
        Assert.Contains("changed in another window", stale.Error);

        await using var verify = new GHOSTDbContext(options);
        Assert.Equal(30m, (await verify.Set<ManualDebtSettlement>().ToListAsync()).Sum(s => s.Amount));
        Assert.Equal(530m, (await verify.Shifts.SingleAsync()).ExpectedCash);
    }

    /// <summary>
    /// zz14 on the browser run: the same tap sent twice with the balance the window was showing. After the first tap the
    /// remaining has moved, so the second one must be answered as the replay it is, not refused as a stale balance.
    /// </summary>
    [Fact]
    public async Task A_repeated_tap_is_a_replay_even_though_the_balance_moved()
    {
        var options = NewDatabase();
        await using var db = new GHOSTDbContext(options);
        var key = await Setup(db);

        var first = await Handler(db).PayAsync(new PayPersonDebtCommand(key, 30m, Admin, null, "pay-tap", ExpectedRemaining: 125m));
        Assert.True(first.IsSuccess, first.Error);

        var again = await Handler(db).PayAsync(new PayPersonDebtCommand(key, 30m, Admin, null, "pay-tap", ExpectedRemaining: 125m));
        Assert.True(again.IsSuccess, again.Error);
        Assert.True(again.Value!.Replay);
        Assert.Equal(95m, again.Value.Remaining);

        await using var verify = new GHOSTDbContext(options);
        Assert.Equal(30m, (await verify.Set<ManualDebtSettlement>().ToListAsync()).Sum(s => s.Amount));
    }

    [Fact]
    public async Task A_payment_carries_the_balance_it_was_shown_and_goes_through_when_it_still_matches()
    {
        var options = NewDatabase();
        await using var db = new GHOSTDbContext(options);
        var key = await Setup(db);

        var result = await Handler(db).PayAsync(new PayPersonDebtCommand(key, 30m, Admin, null, "pay-fresh", ExpectedRemaining: 125m));

        Assert.True(result.IsSuccess, result.Error);
        Assert.Equal(95m, result.Value!.Remaining);
    }
}
