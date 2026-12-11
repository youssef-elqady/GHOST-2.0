using GHOST.Application.Abstractions.Persistence;
using GHOST.Application.Customers;
using GHOST.Application.Debts;
using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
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

    private static PeopleDebtPaymentHandler Handler(GHOSTDbContext db, IAtomicUnitOfWork? atomic = null) => new(
        new PeopleDebtQueries(db),
        new DebtsHandler(new DebtStore(db), new ShiftRepository(db), new UnitOfWork(db), new AuditTrail(db)),
        new ManualDebtsHandler(new ManualDebtRepository(db), new ShiftRepository(db), new UnitOfWork(db), new AuditTrail(db), new CustomerStore(db), new WorkerStore(db), new TreasuryRepository(db)),
        // The wrapper is required now (review P0-1). In memory there is no transaction, so the pass-through wrapper is the
        // same code path the in-memory provider takes in the app; the rollback itself is proven on SQL Server.
        atomic ?? new UnitOfWork(db));

    private sealed class CountingAtomic : IAtomicUnitOfWork
    {
        public int Runs { get; private set; }
        public bool Commit { get; private set; }
        public async Task<(bool Commit, T Value)> InTransactionAsync<T>(Func<CancellationToken, Task<(bool Commit, T Value)>> work, CancellationToken cancellationToken = default)
        {
            Runs++;
            var result = await work(cancellationToken);
            Commit = result.Commit;
            return result;
        }
    }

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
    public async Task Replaying_an_exact_settlement_answers_the_original_amount_instead_of_a_fresh_zero()
    {
        // Review P1-4 / P2-5. The first tap settles the person exactly, so the second tap found nothing open and answered
        // "no open debt" (or, after the first fix, "paid 0"). A replay must answer what the first tap actually paid.
        var options = NewDatabase();
        await using var db = new GHOSTDbContext(options);
        var key = await Setup(db);

        var first = await Handler(db).PayAsync(new PayPersonDebtCommand(key, 125m, Admin, "سداد كامل", "pay-exact"));
        Assert.True(first.IsSuccess, first.Error);
        Assert.Equal(0m, first.Value!.Remaining);

        var replay = await Handler(db).PayAsync(new PayPersonDebtCommand(key, 125m, Admin, "سداد كامل", "pay-exact"));

        Assert.True(replay.IsSuccess, replay.Error);
        Assert.True(replay.Value!.Replay);
        Assert.Equal(125m, replay.Value.Paid);
        await using var verify = new GHOSTDbContext(options);
        Assert.Equal(125m, (await verify.Set<ManualDebtSettlement>().ToListAsync()).Sum(s => s.Amount));
    }

    [Fact]
    public async Task The_whole_person_payment_runs_inside_one_transaction()
    {
        // Review P1-4. Before this, every slice saved itself: a failure on the second source left the first one paid. The
        // handler now hands the whole plan to the atomic unit of work, which rolls all of it back unless the plan finished.
        // The rollback itself can only be proven on SQL Server (the in-memory provider has no transactions); this pins the
        // wiring that makes the rollback possible.
        var options = NewDatabase();
        await using var db = new GHOSTDbContext(options);
        var key = await Setup(db);
        var atomic = new CountingAtomic();

        var result = await Handler(db, atomic).PayAsync(new PayPersonDebtCommand(key, 30m, Admin, null, "pay-atomic"));

        Assert.True(result.IsSuccess, result.Error);
        Assert.Equal(1, atomic.Runs);
        Assert.True(atomic.Commit);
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

    // Reviewer round 5, 4 Dec 2026 (P2): the refunded invoice was still listed as a debt and sat first as the oldest source,
    // so paying the person 10 was refused by the debt handler and the whole payment rolled back.
    [Fact]
    public async Task A_person_payment_succeeds_when_a_refunded_invoice_is_still_around()
    {
        var options = NewDatabase();
        await using var db = new GHOSTDbContext(options);
        var customer = Customer.Create("رضا", null, Admin);
        await db.Customers.AddAsync(customer);
        var day = new BusinessDay(new DateOnly(2026, 12, 4));
        var shift = day.OpenShift(Admin, 500m);
        await db.BusinessDays.AddAsync(day);
        var cola = Product.CreateActive("Cola", null, null, "Drinks", "can", 100m, Admin);
        cola.ApplyMovement(StockMovementType.Purchase, 10, Admin, "seed", unitCost: 1m);
        await db.Products.AddAsync(cola);
        await db.SaveChangesAsync();

        // Sold for 100, 40 received: a 60 debt. Refunded inside the window, which cancels the debt but keeps the columns.
        var sale = Sale.CheckoutCash(shift, Admin, "GS-R5-0002", new[] { new Sale.ProductLine(cola, 1) }, null, null, null,
            amountReceived: 40m, debtCustomerName: "رضا", customerId: customer.Id, allowDebt: true);
        await db.Sales.AddAsync(sale);
        await db.SaveChangesAsync();
        sale.RefundAll(Admin, "غلط في الفاتورة", false, shift, new Dictionary<Guid, Product> { [cola.Id] = cola });
        await db.SaveChangesAsync();

        await Task.Delay(10);
        await db.Set<ManualDebt>().AddAsync(ManualDebt.Create("رضا", customer.Id, null, 25m, "دين يدوي", Admin));
        await db.SaveChangesAsync();

        var handler = Handler(db);
        var result = await handler.PayAsync(new PayPersonDebtCommand($"customer:{customer.Id}", 10m, Admin, null, "r5-pay"));

        Assert.True(result.IsSuccess, result.Error);
        var manual = await db.Set<ManualDebt>().SingleAsync();
        Assert.Equal(10m, manual.SettledAmount);
    }
}
