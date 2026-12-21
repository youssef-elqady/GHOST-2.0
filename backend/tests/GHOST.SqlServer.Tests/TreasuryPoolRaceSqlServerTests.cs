using System.Collections.Concurrent;
using GHOST.Application.Abstractions.Persistence;
using GHOST.Application.Cash;
using GHOST.Application.Expenses;
using GHOST.Application.Inventory;
using GHOST.Application.Payables;
using GHOST.Application.Sales;
using GHOST.Application.Suppliers;
using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Infrastructure.Persistence;
using GHOST.Infrastructure.Persistence.Repositories;
using Microsoft.EntityFrameworkCore;

namespace GHOST.SqlServer.Tests;

/// <summary>
/// Phase 1 of the treasury baseline, on a real SQL Server (scratch database only). Nothing in this file changes product
/// code: it writes down, as executable tests, the invariant the single pool lock is meant to give - a check and the
/// write it authorises are one serialised unit, so two requests can never take the same cash twice.
///
/// How a race is made deterministic instead of hopeful: every request in a race is given its own treasury repository
/// wrapper (<see cref="RendezvousTreasuryRepository"/>). The wrapper lets the request read the treasury cash-in balances -
/// the last read the pool total is computed from - and then holds it until the other request has read too, or until a
/// bounded wait says the other one cannot read yet because the first still holds the pool lock. So on the current code
/// both requests provably read the same pool before either writes; on the fixed code the second one is serialised and
/// the wait gives up instead of hanging the suite. Every test asserts the END STATE (the rows and the drawer), never the
/// exception a loser happened to throw, because the same defect can surface as a 500, a 400 or a silent extra row.
///
/// None of this has been executed locally: this machine has no .NET SDK and no SQL Server, so CI is the first run.
/// </summary>
public sealed class TreasuryPoolRaceSqlServerTests : IAsyncLifetime
{
    private readonly Xunit.Abstractions.ITestOutputHelper _output;
    public TreasuryPoolRaceSqlServerTests(Xunit.Abstractions.ITestOutputHelper output) => _output = output;

    public Task InitializeAsync() => ScratchDb.EnterAsync();
    public Task DisposeAsync() => ScratchDb.LeaveAsync();

    // ---------------------------------------------------------------------------------------------------------------
    // Path helpers
    // ---------------------------------------------------------------------------------------------------------------

    private static TreasuryHandler TreasuryFor(GHOSTDbContext db, ITreasuryRepository? treasury = null, IUnitOfWork? unitOfWork = null)
        => new(new ShiftRepository(db), treasury ?? new TreasuryRepository(db), unitOfWork ?? new UnitOfWork(db), new AuditTrail(db),
            new SqlWriteTransaction(db));

    private static RendezvousTreasuryRepository RendezvousFor(GHOSTDbContext db, PoolRendezvous rendezvous)
        => new(new TreasuryRepository(db), rendezvous);

    private static string NewKey(string prefix) => prefix + "-" + Guid.NewGuid().ToString("N")[..10];

    private static async Task CloseShiftAsync(Guid shiftId, decimal countedCash)
    {
        await using var db = ScratchDb.NewContext();
        var shift = await db.Shifts.FirstAsync(s => s.Id == shiftId);
        shift.Close(countedCash, "CI: counted at close");
        await db.SaveChangesAsync();
    }

    /// <summary>A business day whose one shift is already closed, so the pool answers from that closed drawer. The day is
    /// closed with it: the schema allows one open day and one open shift in the whole database. Returns the seeded admin
    /// actor, the shift's staff member and the shift id - the same three values <see cref="ScratchDb.SeedOpenShiftAsync"/>
    /// returns, so a caller can act as the admin without making the staff member the actor.</summary>
    private static async Task<(Guid Admin, Guid Staff, Guid ShiftId)> SeedClosedShiftAsync(decimal openingCash, decimal countedCash)
    {
        var admin = await ScratchDb.SeedUserAsync("adm");
        var staff = await ScratchDb.SeedUserAsync("stf");
        Guid shiftId;
        await using (var db = ScratchDb.NewContext())
        {
            if (await db.Shifts.AnyAsync(s => s.Status == ShiftStatus.Open))
                throw new InvalidOperationException("A shift is already open; this helper needs a database with none.");
            if (await db.BusinessDays.AnyAsync(d => !d.IsClosed))
                throw new InvalidOperationException("A business day is already open; this helper needs a database with none.");

            var date = DateOnly.FromDayNumber(new Random().Next(
                DateOnly.Parse("2100-01-01").DayNumber, DateOnly.Parse("2900-01-01").DayNumber));
            var day = new BusinessDay(date);
            var shift = day.OpenShift(staff, openingCash);
            db.BusinessDays.Add(day);
            await db.SaveChangesAsync();
            shiftId = shift.Id;
        }

        await using (var db = ScratchDb.NewContext())
        {
            var day = await db.BusinessDays.Include(d => d.Shifts).SingleAsync(d => d.Shifts.Any(s => s.Id == shiftId));
            foreach (var shift in day.Shifts.Where(s => s.Status == ShiftStatus.Open))
                shift.Close(countedCash, "CI: counted at close");
            if (!day.IsClosed)
                day.Close();
            await db.SaveChangesAsync();
        }

        return (admin, staff, shiftId);
    }

    private static async Task<decimal> PoolTotalAsync()
    {
        await using var db = ScratchDb.NewContext();
        var pool = await TreasuryFor(db).GetPoolAsync();
        Assert.True(pool.IsSuccess, pool.Error);
        return pool.Value!.PoolTotal;
    }

    private static async Task<Guid> SellOneAsync(Guid shiftId, Guid actorUserId, Guid productId, string key)
    {
        await using var db = ScratchDb.NewContext();
        var handler = new SaleHandler(
            new SaleRepository(db), new ProductRepository(db), new ShiftRepository(db), new SessionRepository(db),
            new UnitOfWork(db), new AuditTrail(db), StockGates.For(db), writeTransaction: new SqlWriteTransaction(db));
        var result = await handler.CheckoutCashAsync(new CheckoutCommand(
            shiftId, actorUserId, false, new[] { new SaleLineInput(productId, 1m) }, null, null, key));
        Assert.True(result.IsSuccess, "the seed invoice was refused: " + result.Error);
        return result.Value!.Id;
    }

    /// <summary>Starts both requests at the same instant. The rendezvous inside each request does the interleaving.</summary>
    private static async Task RunBothAsync(Func<Task> first, Func<Task> second)
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task Wrap(Func<Task> work)
        {
            await gate.Task;
            await work();
        }

        var calls = new[] { Wrap(first), Wrap(second) };
        gate.SetResult();
        await Task.WhenAll(calls);
    }

    private void PrintOutcomes(ConcurrentBag<string> outcomes)
    {
        foreach (var outcome in outcomes.OrderBy(o => o, StringComparer.Ordinal))
            _output.WriteLine("outcome: " + outcome);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // T1 - P6 owner collection, on a closed drawer
    // ---------------------------------------------------------------------------------------------------------------

    [ScratchFact]
    public async Task T1_two_owner_collections_racing_on_a_closed_drawer_never_take_more_than_it_held()
    {
        var (admin, _, shiftId) = await ScratchDb.SeedOpenShiftAsync(1000m);
        await CloseShiftAsync(shiftId, 1000m);

        var rendezvous = new PoolRendezvous();
        var outcomes = new ConcurrentBag<string>();

        async Task RunAsync(string label, string key)
        {
            await using var db = ScratchDb.NewContext();
            var handler = TreasuryFor(db, RendezvousFor(db, rendezvous));
            try
            {
                var result = await handler.CollectAsync(new CollectFromTreasuryCommand(admin, 700m, "CI: سباق تحصيل", key));
                outcomes.Add(result.IsSuccess
                    ? $"{label}: collected {result.Value!.Amount} (draw {result.Value.DrawId})"
                    : $"{label}: refused {result.Error}");
            }
            catch (Exception exception)
            {
                outcomes.Add($"{label}: threw {exception.GetType().Name}");
            }
        }

        await RunBothAsync(() => RunAsync("A", NewKey("t1-a")), () => RunAsync("B", NewKey("t1-b")));

        await using var check = ScratchDb.NewContext();
        var taken = await check.Set<TreasuryDrawPart>().AsNoTracking()
            .Where(p => p.ShiftId == shiftId && !p.ShiftWasOpen)
            .SumAsync(p => (decimal?)p.Amount) ?? 0m;
        var draws = await check.Set<TreasuryDraw>().AsNoTracking().Include(d => d.Parts)
            .Where(d => d.IdempotencyKey != null && d.IdempotencyKey.StartsWith("t1-"))
            .ToListAsync();

        PrintOutcomes(outcomes);
        _output.WriteLine($"taken from the closed drawer: {taken}; requests that reached the pool read: {rendezvous.Arrived}");

        Assert.Equal(2, rendezvous.Arrived);
        Assert.NotEmpty(draws);
        Assert.All(draws, draw => Assert.Equal(draw.Amount, draw.Parts.Sum(part => part.Amount)));
        // The invariant: the cash in one closed drawer can leave it once.
        Assert.True(taken <= 1000m, $"the drawer held 1000 and {taken} was taken out of it");
    }

    // ---------------------------------------------------------------------------------------------------------------
    // T2 - P1 expense paid from the treasury, on a closed drawer
    // ---------------------------------------------------------------------------------------------------------------

    [ScratchFact]
    public async Task T2_two_expenses_racing_from_the_treasury_never_take_more_than_the_drawer_held()
    {
        var (admin, _, shiftId) = await ScratchDb.SeedOpenShiftAsync(1000m);
        await CloseShiftAsync(shiftId, 1000m);

        var rendezvous = new PoolRendezvous();
        var outcomes = new ConcurrentBag<string>();

        async Task RunAsync(string label, string key)
        {
            await using var db = ScratchDb.NewContext();
            var handler = new ExpensesHandler(
                new MoneyLedgerRepository(db), new ShiftRepository(db), new UnitOfWork(db), new AuditTrail(db),
                new AdminPayableStore(db), TreasuryFor(db, RendezvousFor(db, rendezvous)), writeTransaction: new SqlWriteTransaction(db));
            try
            {
                var result = await handler.RecordAsync(new RecordExpenseEntryCommand(
                    admin, "كهرباء", 700m, DateTimeOffset.UtcNow, MoneySource.Treasury, null, "CI: سباق مصروف", key));
                outcomes.Add(result.IsSuccess
                    ? $"{label}: recorded {result.Value!.Amount}"
                    : $"{label}: refused {result.Error}");
            }
            catch (Exception exception)
            {
                outcomes.Add($"{label}: threw {exception.GetType().Name}");
            }
        }

        await RunBothAsync(() => RunAsync("A", NewKey("t2-a")), () => RunAsync("B", NewKey("t2-b")));

        await using var check = ScratchDb.NewContext();
        var taken = await check.Set<TreasuryDrawPart>().AsNoTracking()
            .Where(p => p.ShiftId == shiftId && !p.ShiftWasOpen)
            .SumAsync(p => (decimal?)p.Amount) ?? 0m;

        PrintOutcomes(outcomes);
        _output.WriteLine($"taken from the closed drawer: {taken}; requests that reached the pool read: {rendezvous.Arrived}");

        Assert.Equal(2, rendezvous.Arrived);
        Assert.True(taken <= 1000m, $"the drawer held 1000 and {taken} was taken out of it");
    }

    // ---------------------------------------------------------------------------------------------------------------
    // T3 - P6 collecting against money that came in outside a drawer (P7)
    // ---------------------------------------------------------------------------------------------------------------

    [ScratchFact]
    public async Task T3_two_collections_racing_on_treasury_cash_ins_never_take_more_than_the_pool_held()
    {
        var (admin, _, shiftId) = await ScratchDb.SeedOpenShiftAsync(0m);
        await CloseShiftAsync(shiftId, 0m);

        // The pool now comes from treasury cash-ins only. One of them is this test's, so the pool is never empty even in
        // a database where no other test ever wrote one.
        await using (var seed = ScratchDb.NewContext())
        {
            var handler = TreasuryFor(seed);
            var seeded = await handler.RecordCashInAsync(new RecordTreasuryCashInCommand(
                admin, 800m, TreasuryCashPurpose.DebtCollection, null, NewKey("t3-seed")));
            Assert.True(seeded.IsSuccess, seeded.Error);
        }

        // The amounts are a share of the pool this database really holds rather than a fixed 700: the allocation takes the
        // oldest cash-in first, so a fixed amount could be covered by another row and the test would prove nothing.
        var poolBefore = await PoolTotalAsync();
        Assert.True(poolBefore > 0m, "the pool has to hold something for this test to mean anything");
        var amount = decimal.Round(poolBefore * 0.6m, 2);
        Assert.True(amount > 0m);

        var rendezvous = new PoolRendezvous();
        var outcomes = new ConcurrentBag<string>();
        var drawIds = new ConcurrentBag<Guid>();

        async Task RunAsync(string label, string key)
        {
            await using var db = ScratchDb.NewContext();
            var handler = TreasuryFor(db, RendezvousFor(db, rendezvous));
            try
            {
                var result = await handler.CollectAsync(new CollectFromTreasuryCommand(admin, amount, "CI: سباق تحصيل على cash-in", key));
                if (result.IsSuccess)
                {
                    drawIds.Add(result.Value!.DrawId);
                    outcomes.Add($"{label}: collected {result.Value.Amount}");
                }
                else
                {
                    outcomes.Add($"{label}: refused {result.Error}");
                }
            }
            catch (Exception exception)
            {
                outcomes.Add($"{label}: threw {exception.GetType().Name}");
            }
        }

        await RunBothAsync(() => RunAsync("A", NewKey("t3-a")), () => RunAsync("B", NewKey("t3-b")));

        var ids = drawIds.ToArray();
        await using var check = ScratchDb.NewContext();
        var taken = ids.Length == 0
            ? 0m
            : await check.Set<TreasuryDrawPart>().AsNoTracking()
                .Where(p => p.CashInId != null && ids.Contains(p.DrawId))
                .SumAsync(p => (decimal?)p.Amount) ?? 0m;

        PrintOutcomes(outcomes);
        _output.WriteLine($"pool before the race: {poolBefore}; each request asked for {amount}; taken: {taken}; reads: {rendezvous.Arrived}");

        Assert.Equal(2, rendezvous.Arrived);
        Assert.True(taken <= poolBefore, $"the pool held {poolBefore} and {taken} was collected from it");
    }

    // ---------------------------------------------------------------------------------------------------------------
    // T11 - P4 two different receipts paid from the treasury, same closed drawer
    // ---------------------------------------------------------------------------------------------------------------

    [ScratchFact]
    public async Task T11_two_stock_receipts_paid_from_the_treasury_never_take_more_than_the_drawer_held()
    {
        var (admin, _, shiftId) = await ScratchDb.SeedOpenShiftAsync(1000m);
        var firstProduct = await ScratchDb.SeedProductAsync(admin, 10m, stock: 0);
        var secondProduct = await ScratchDb.SeedProductAsync(admin, 10m, stock: 0);
        await CloseShiftAsync(shiftId, 1000m);

        var rendezvous = new PoolRendezvous();
        var outcomes = new ConcurrentBag<string>();

        async Task RunAsync(string label, Guid productId, string key)
        {
            await using var db = ScratchDb.NewContext();
            var handler = new StockReceiptHandler(
                new StockReceiptRepository(db), new ProductRepository(db), new ShiftRepository(db),
                new UnitOfWork(db), new AuditTrail(db), StockGates.For(db), new SqlWriteTransaction(db),
                treasury: TreasuryFor(db, RendezvousFor(db, rendezvous)));
            try
            {
                var result = await handler.CreateAsync(new CreateReceiptCommand(
                    shiftId, admin, "مورد سباق", new[] { new ReceiptLineInput(productId, 7m, 100m, null) },
                    IdempotencyKey: key, PaymentTerms: StockReceiptPaymentTerms.PaidFromTreasury));
                outcomes.Add(result.IsSuccess
                    ? $"{label}: received {result.Value!.TotalCost}"
                    : $"{label}: refused {result.Error}");
            }
            catch (Exception exception)
            {
                outcomes.Add($"{label}: threw {exception.GetType().Name}");
            }
        }

        await RunBothAsync(
            () => RunAsync("A", firstProduct, NewKey("t11-a")),
            () => RunAsync("B", secondProduct, NewKey("t11-b")));

        await using var check = ScratchDb.NewContext();
        var taken = await check.Set<TreasuryDrawPart>().AsNoTracking()
            .Where(p => p.ShiftId == shiftId && !p.ShiftWasOpen)
            .SumAsync(p => (decimal?)p.Amount) ?? 0m;

        PrintOutcomes(outcomes);
        _output.WriteLine($"taken from the closed drawer: {taken}; reads: {rendezvous.Arrived}");

        Assert.Equal(2, rendezvous.Arrived);
        Assert.True(taken <= 1000m, $"the drawer held 1000 and {taken} was taken out of it");
    }

    // ---------------------------------------------------------------------------------------------------------------
    // T11b - P4 the same hole when the two receipts are recorded against two different closed drawers
    // ---------------------------------------------------------------------------------------------------------------

    [ScratchFact]
    public async Task T11b_two_receipts_on_two_different_closed_drawers_never_take_more_than_the_pool_held()
    {
        // The receipt path already holds an UPDLOCK on the shift the receipt is recorded against, so two receipts on the
        // SAME shift are serialised by that row lock and never reach the pool at the same time. The hole is wider than
        // that: a receipt recorded against an older shift locks a different row, and both then draw from the one closed
        // drawer the pool answers from. That is the shape this test pins.
        var (admin, olderStaff, olderShift) = await SeedClosedShiftAsync(1000m, 1000m);
        var (_, latestStaff, latestShift) = await SeedClosedShiftAsync(1000m, 1000m);
        var firstProduct = await ScratchDb.SeedProductAsync(admin, 10m, stock: 0);
        var secondProduct = await ScratchDb.SeedProductAsync(admin, 10m, stock: 0);

        var rendezvous = new PoolRendezvous();
        var outcomes = new ConcurrentBag<string>();

        async Task RunAsync(string label, Guid shiftId, Guid productId, string key)
        {
            await using var db = ScratchDb.NewContext();
            var handler = new StockReceiptHandler(
                new StockReceiptRepository(db), new ProductRepository(db), new ShiftRepository(db),
                new UnitOfWork(db), new AuditTrail(db), StockGates.For(db), new SqlWriteTransaction(db),
                treasury: TreasuryFor(db, RendezvousFor(db, rendezvous)));
            try
            {
                var result = await handler.CreateAsync(new CreateReceiptCommand(
                    shiftId, admin, "مورد سباق", new[] { new ReceiptLineInput(productId, 7m, 100m, null) },
                    IdempotencyKey: key, PaymentTerms: StockReceiptPaymentTerms.PaidFromTreasury));
                outcomes.Add(result.IsSuccess
                    ? $"{label}: received {result.Value!.TotalCost}"
                    : $"{label}: refused {result.Error}");
            }
            catch (Exception exception)
            {
                outcomes.Add($"{label}: threw {exception.GetType().Name}");
            }
        }

        await RunBothAsync(
            () => RunAsync("older-drawer", olderShift, firstProduct, NewKey("t11b-a")),
            () => RunAsync("latest-drawer", latestShift, secondProduct, NewKey("t11b-b")));

        // The pool answers from the latest closed drawer, so that is the drawer both settlements take their money from.
        await using var check = ScratchDb.NewContext();
        var taken = await check.Set<TreasuryDrawPart>().AsNoTracking()
            .Where(p => p.ShiftId == latestShift && !p.ShiftWasOpen)
            .SumAsync(p => (decimal?)p.Amount) ?? 0m;

        PrintOutcomes(outcomes);
        _output.WriteLine($"taken from the latest closed drawer ({latestShift}): {taken}; reads: {rendezvous.Arrived}; staff {olderStaff:N}/{latestStaff:N}");

        Assert.Equal(2, rendezvous.Arrived);
        Assert.True(taken <= 1000m, $"the drawer held 1000 and {taken} was taken out of it");
    }

    // ---------------------------------------------------------------------------------------------------------------
    // T8 - the open drawer stays safe
    // ---------------------------------------------------------------------------------------------------------------

    [ScratchFact]
    public async Task T8_two_collections_racing_on_the_open_drawer_never_make_it_negative()
    {
        var (admin, _, shiftId) = await ScratchDb.SeedOpenShiftAsync(1000m);

        var rendezvous = new PoolRendezvous();
        var outcomes = new ConcurrentBag<string>();

        async Task RunAsync(string label, string key)
        {
            await using var db = ScratchDb.NewContext();
            var handler = TreasuryFor(db, RendezvousFor(db, rendezvous));
            try
            {
                var result = await handler.CollectAsync(new CollectFromTreasuryCommand(admin, 700m, "CI: سباق على الدرج المفتوح", key));
                outcomes.Add(result.IsSuccess
                    ? $"{label}: collected {result.Value!.Amount}"
                    : $"{label}: refused {result.Error}");
            }
            catch (Exception exception)
            {
                outcomes.Add($"{label}: threw {exception.GetType().Name}");
            }
        }

        await RunBothAsync(() => RunAsync("A", NewKey("t8-a")), () => RunAsync("B", NewKey("t8-b")));

        await using var check = ScratchDb.NewContext();
        var shift = await check.Shifts.AsNoTracking().SingleAsync(s => s.Id == shiftId);
        var taken = await check.Set<TreasuryDrawPart>().AsNoTracking()
            .Where(p => p.ShiftId == shiftId && p.ShiftWasOpen)
            .SumAsync(p => (decimal?)p.Amount) ?? 0m;

        PrintOutcomes(outcomes);
        _output.WriteLine($"drawer expected cash: {shift.ExpectedCash}; taken while open: {taken}; reads: {rendezvous.Arrived}");

        Assert.Equal(2, rendezvous.Arrived);
        // The money has to stay safe whatever the two requests answer. The answer itself is recorded above, not asserted:
        // the drawer's row version is what protects it today, and the shape of the refusal is the second phase's work.
        Assert.True(shift.ExpectedCash >= 0m);
        Assert.True(taken <= 1000m, $"the drawer held 1000 and {taken} was taken out of it");
        Assert.Equal(1000m - taken, shift.ExpectedCash);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // T-P2 - P2 supplier payment from the treasury
    // ---------------------------------------------------------------------------------------------------------------

    [ScratchFact]
    public async Task TP2_two_supplier_payments_racing_from_the_treasury_never_take_more_than_the_drawer_held()
    {
        var (admin, _, shiftId) = await ScratchDb.SeedOpenShiftAsync(1000m);
        var productId = await ScratchDb.SeedProductAsync(admin, 10m, stock: 0);
        const string supplier = "مورد سباق الدفع";

        // A credit receipt is what puts a balance on the supplier's account, so a payment is allowed at all.
        Guid receiptId;
        await using (var db = ScratchDb.NewContext())
        {
            var receipts = new StockReceiptHandler(
                new StockReceiptRepository(db), new ProductRepository(db), new ShiftRepository(db),
                new UnitOfWork(db), new AuditTrail(db), StockGates.For(db), new SqlWriteTransaction(db));
            var receipt = await receipts.CreateAsync(new CreateReceiptCommand(
                shiftId, admin, supplier, new[] { new ReceiptLineInput(productId, 20m, 100m, null) },
                IdempotencyKey: NewKey("tp2-credit"), PaymentTerms: StockReceiptPaymentTerms.OnCredit));
            Assert.True(receipt.IsSuccess, receipt.Error);
            receiptId = receipt.Value!.Id;
        }

        await CloseShiftAsync(shiftId, 1000m);

        var rendezvous = new PoolRendezvous();
        var outcomes = new ConcurrentBag<string>();

        async Task RunAsync(string label, string key)
        {
            await using var db = ScratchDb.NewContext();
            var handler = new SupplierPaymentsHandler(
                new MoneyLedgerRepository(db), new ShiftRepository(db), new UnitOfWork(db), new AuditTrail(db),
                TreasuryFor(db, RendezvousFor(db, rendezvous)), writeTransaction: new SqlWriteTransaction(db));
            try
            {
                var result = await handler.RecordAsync(new RecordSupplierPaymentCommand(
                    admin, supplier, 700m, DateTimeOffset.UtcNow, MoneySource.Treasury, null, receiptId,
                    "CI: سباق دفع مورد", key));
                outcomes.Add(result.IsSuccess
                    ? $"{label}: paid {result.Value!.Amount}"
                    : $"{label}: refused {result.Error}");
            }
            catch (Exception exception)
            {
                outcomes.Add($"{label}: threw {exception.GetType().Name}");
            }
        }

        await RunBothAsync(() => RunAsync("A", NewKey("tp2-a")), () => RunAsync("B", NewKey("tp2-b")));

        await using var check = ScratchDb.NewContext();
        var taken = await check.Set<TreasuryDrawPart>().AsNoTracking()
            .Where(p => p.ShiftId == shiftId && !p.ShiftWasOpen)
            .SumAsync(p => (decimal?)p.Amount) ?? 0m;

        PrintOutcomes(outcomes);
        _output.WriteLine($"taken from the closed drawer: {taken}; reads: {rendezvous.Arrived}");

        Assert.Equal(2, rendezvous.Arrived);
        Assert.True(taken <= 1000m, $"the drawer held 1000 and {taken} was taken out of it");
    }

    // ---------------------------------------------------------------------------------------------------------------
    // T-P3 - P3 admin payable settlement from the treasury
    // ---------------------------------------------------------------------------------------------------------------

    [ScratchFact]
    public async Task TP3_two_payable_settlements_racing_from_the_treasury_never_take_more_than_the_drawer_held()
    {
        var (admin, _, shiftId) = await ScratchDb.SeedOpenShiftAsync(1000m);

        // An expense paid from outside the drawer is what creates the payable the venue owes the admin.
        Guid payableId;
        await using (var db = ScratchDb.NewContext())
        {
            var expenses = new ExpensesHandler(
                new MoneyLedgerRepository(db), new ShiftRepository(db), new UnitOfWork(db), new AuditTrail(db),
                new AdminPayableStore(db), TreasuryFor(db), writeTransaction: new SqlWriteTransaction(db));
            var expense = await expenses.RecordAsync(new RecordExpenseEntryCommand(
                admin, "صيانة", 2000m, DateTimeOffset.UtcNow, MoneySource.Outside, null, "CI: مصروف من بره الدرج", NewKey("tp3-seed")));
            Assert.True(expense.IsSuccess, expense.Error);

            var payable = await new AdminPayableStore(db).ForExpenseAsync(expense.Value!.ExpenseId);
            Assert.NotNull(payable);
            payableId = payable!.Id;
        }

        await CloseShiftAsync(shiftId, 1000m);

        var rendezvous = new PoolRendezvous();
        var outcomes = new ConcurrentBag<string>();

        async Task RunAsync(string label, string key)
        {
            await using var db = ScratchDb.NewContext();
            var handler = new AdminPayablesHandler(
                new AdminPayableStore(db), TreasuryFor(db, RendezvousFor(db, rendezvous)),
                new UnitOfWork(db), new AuditTrail(db), new SqlWriteTransaction(db));
            try
            {
                var result = await handler.SettleAsync(new SettleAdminPayableCommand(admin, payableId, 700m, "CI: سباق تسوية", key));
                outcomes.Add(result.IsSuccess
                    ? $"{label}: settled {result.Value!.Amount}"
                    : $"{label}: refused {result.Error}");
            }
            catch (Exception exception)
            {
                outcomes.Add($"{label}: threw {exception.GetType().Name}");
            }
        }

        await RunBothAsync(() => RunAsync("A", NewKey("tp3-a")), () => RunAsync("B", NewKey("tp3-b")));

        await using var check = ScratchDb.NewContext();
        var taken = await check.Set<TreasuryDrawPart>().AsNoTracking()
            .Where(p => p.ShiftId == shiftId && !p.ShiftWasOpen)
            .SumAsync(p => (decimal?)p.Amount) ?? 0m;

        PrintOutcomes(outcomes);
        _output.WriteLine($"taken from the closed drawer: {taken}; reads: {rendezvous.Arrived}");

        Assert.Equal(2, rendezvous.Arrived);
        Assert.True(taken <= 1000m, $"the drawer held 1000 and {taken} was taken out of it");
    }

    // ---------------------------------------------------------------------------------------------------------------
    // T-P7 - P7 two cash-ins with one key
    // ---------------------------------------------------------------------------------------------------------------

    [ScratchFact]
    public async Task TP7_two_cash_ins_with_the_same_key_write_one_row_and_answer_the_same_snapshot()
    {
        var (admin, _, _) = await ScratchDb.SeedOpenShiftAsync(100m);
        var key = NewKey("tp7");
        var outcomes = new ConcurrentBag<string>();
        var ids = new ConcurrentBag<Guid>();

        async Task RunAsync(string label)
        {
            await using var db = ScratchDb.NewContext();
            var handler = TreasuryFor(db);
            try
            {
                var result = await handler.RecordCashInAsync(new RecordTreasuryCashInCommand(
                    admin, 250m, TreasuryCashPurpose.DebtCollection, null, key));
                if (result.IsSuccess)
                {
                    ids.Add(result.Value!.Id);
                    outcomes.Add($"{label}: cash-in {result.Value.Id}");
                }
                else
                {
                    outcomes.Add($"{label}: refused {result.Error}");
                }
            }
            catch (Exception exception)
            {
                outcomes.Add($"{label}: threw {exception.GetType().Name}");
            }
        }

        await RunBothAsync(() => RunAsync("A"), () => RunAsync("B"));

        await using var check = ScratchDb.NewContext();
        var rows = await check.Set<TreasuryCashIn>().AsNoTracking().Where(c => c.IdempotencyKey == key).ToListAsync();

        PrintOutcomes(outcomes);
        _output.WriteLine($"rows written for the key: {rows.Count}");

        Assert.Single(rows);
        // One key, one movement, one answer: the retry is told what the first tap did, not handed a conflict.
        Assert.Equal(2, ids.Count);
        Assert.Single(ids.Distinct());
    }

    // ---------------------------------------------------------------------------------------------------------------
    // T-P8 - P8 refund paid back out of the treasury with no shift open
    // ---------------------------------------------------------------------------------------------------------------

    [ScratchFact]
    public async Task TP8_two_refunds_racing_with_no_shift_open_never_pay_back_more_than_the_pool_held()
    {
        var (admin, staff, shiftId) = await ScratchDb.SeedOpenShiftAsync(0m);

        // The pool has to hold something for a refund to be paid out of it at all.
        await using (var seed = ScratchDb.NewContext())
        {
            var handler = TreasuryFor(seed);
            var seeded = await handler.RecordCashInAsync(new RecordTreasuryCashInCommand(
                admin, 1000m, TreasuryCashPurpose.DebtCollection, null, NewKey("tp8-seed")));
            Assert.True(seeded.IsSuccess, seeded.Error);
        }

        // Each refund is worth more than half the pool, so two of them cannot both be paid out of it. The figure is taken
        // from the pool this database really holds, because the check the refund makes is against the whole pool.
        var poolBeforeSales = await PoolTotalAsync();
        // A sale price has to be a whole number of EGP (BD-13), so the figure is rounded to the pound rather than to
        // piastres: 60% of the pool still cannot be paid twice out of it.
        var price = decimal.Round(poolBeforeSales * 0.6m, 0, MidpointRounding.AwayFromZero);
        Assert.True(price > 0m);

        var firstProduct = await ScratchDb.SeedProductAsync(admin, price, stock: 5);
        var secondProduct = await ScratchDb.SeedProductAsync(admin, price, stock: 5);
        var firstSale = await SellOneAsync(shiftId, staff, firstProduct, NewKey("tp8-sale-a"));
        var secondSale = await SellOneAsync(shiftId, staff, secondProduct, NewKey("tp8-sale-b"));

        // No shift open is what sends a refund to the treasury instead of a drawer.
        await CloseShiftAsync(shiftId, 0m);
        var poolBeforeRefunds = await PoolTotalAsync();

        var rendezvous = new PoolRendezvous();
        var outcomes = new ConcurrentBag<string>();

        async Task RunAsync(string label, Guid saleId)
        {
            await using var db = ScratchDb.NewContext();
            var handler = new SaleHandler(
                new SaleRepository(db), new ProductRepository(db), new ShiftRepository(db), new SessionRepository(db),
                new UnitOfWork(db), new AuditTrail(db), StockGates.For(db), writeTransaction: new SqlWriteTransaction(db),
                treasury: RendezvousFor(db, rendezvous));
            try
            {
                var result = await handler.RefundAsync(saleId, admin, "CI: سباق استرداد", false, null);
                outcomes.Add(result.IsSuccess
                    ? $"{label}: refunded {result.Value!.PaidTotal}"
                    : $"{label}: refused {result.Error}");
            }
            catch (Exception exception)
            {
                outcomes.Add($"{label}: threw {exception.GetType().Name}");
            }
        }

        await RunBothAsync(() => RunAsync("A", firstSale), () => RunAsync("B", secondSale));

        await using var check = ScratchDb.NewContext();
        var paidBack = await check.Set<TreasuryCashIn>().AsNoTracking()
            .Where(c => c.Purpose == TreasuryCashPurpose.Refund && (c.SourceId == firstSale || c.SourceId == secondSale))
            .SumAsync(c => (decimal?)c.Amount) ?? 0m;

        PrintOutcomes(outcomes);
        _output.WriteLine($"pool before the refunds: {poolBeforeRefunds}; paid back: {paidBack}; reads: {rendezvous.Arrived}");

        Assert.Equal(2, rendezvous.Arrived);
        Assert.True(paidBack <= poolBeforeRefunds, $"the pool held {poolBeforeRefunds} and {paidBack} was paid back out of it");
    }

    // ---------------------------------------------------------------------------------------------------------------
    // T-P9 - P9 reversing one expense twice
    // ---------------------------------------------------------------------------------------------------------------

    [ScratchFact]
    public async Task TP9_two_reversals_of_one_expense_put_the_money_back_once()
    {
        var (admin, _, shiftId) = await ScratchDb.SeedOpenShiftAsync(1000m);

        Guid expenseId;
        await using (var db = ScratchDb.NewContext())
        {
            var expenses = new ExpensesHandler(
                new MoneyLedgerRepository(db), new ShiftRepository(db), new UnitOfWork(db), new AuditTrail(db),
                new AdminPayableStore(db), TreasuryFor(db), writeTransaction: new SqlWriteTransaction(db));
            var paid = await expenses.RecordAsync(new RecordExpenseEntryCommand(
                admin, "كهرباء", 400m, DateTimeOffset.UtcNow, MoneySource.Treasury, null, "CI: مصروف بيتعكس", NewKey("tp9-seed")));
            Assert.True(paid.IsSuccess, paid.Error);
            expenseId = paid.Value!.ExpenseId;
        }

        var outcomes = new ConcurrentBag<string>();

        async Task RunAsync(string label)
        {
            await using var db = ScratchDb.NewContext();
            var expenses = new ExpensesHandler(
                new MoneyLedgerRepository(db), new ShiftRepository(db), new UnitOfWork(db), new AuditTrail(db),
                new AdminPayableStore(db), TreasuryFor(db), writeTransaction: new SqlWriteTransaction(db));
            try
            {
                var result = await expenses.ReverseAsync(new ReverseExpenseEntryCommand(admin, expenseId, "CI: عكس"));
                outcomes.Add(result.IsSuccess
                    ? $"{label}: reversed {result.Value!.Amount}"
                    : $"{label}: refused {result.Error}");
            }
            catch (Exception exception)
            {
                outcomes.Add($"{label}: threw {exception.GetType().Name}");
            }
        }

        await RunBothAsync(() => RunAsync("A"), () => RunAsync("B"));

        await using var check = ScratchDb.NewContext();
        var reversals = await check.ExpenseEntries.AsNoTracking().CountAsync(e => e.ReversalOfId == expenseId);
        var returnedToDrawer = await check.CashTransactions.AsNoTracking()
            .Where(c => c.SourceType == nameof(ExpenseEntry) && c.SourceId == expenseId
                        && c.Direction == CashDirection.In)
            .SumAsync(c => (decimal?)c.Amount) ?? 0m;
        var shift = await check.Shifts.AsNoTracking().SingleAsync(s => s.Id == shiftId);

        PrintOutcomes(outcomes);
        _output.WriteLine($"reversal rows: {reversals}; returned into the drawer: {returnedToDrawer}; drawer now: {shift.ExpectedCash}");

        // P9 is the reversal direction the analysis left unconfirmed: the money comes back as a cash movement INTO the
        // open drawer (Adjustment/In), not as a treasury cash-in. The invariant is that the 400 comes back once.
        Assert.Equal(1, reversals);
        Assert.True(returnedToDrawer <= 400m, $"the expense was 400 and {returnedToDrawer} was put back");
        Assert.True(shift.ExpectedCash <= 1000m, $"the drawer held 1000 and is now {shift.ExpectedCash}");
    }

    // ---------------------------------------------------------------------------------------------------------------
    // T12 - the lock ORDER, across two different paths.
    //
    // Until 21 Dec 2026 these two took the same two locks in opposite orders: a treasury-paid stock receipt took the
    // treasury pool first and its idempotency key second, while a supplier payment took its key first and the pool
    // second. Two requests that crossed in that window form the textbook cycle, and no single-path race test can see
    // it because each path on its own is consistent. After the fix both take: key, treasury, Shift, Products by Id.
    //
    // There is no rendezvous here on purpose. The pool lock is what serialises them; a request that cannot get it
    // within the 10-second timeout is refused, and a real deadlock arrives as an exception. So the test asserts the
    // two things that matter: nothing deadlocked, and the closed drawer was never overdrawn.
    // ---------------------------------------------------------------------------------------------------------------

    [ScratchFact]
    public async Task T12_a_treasury_receipt_and_a_supplier_payment_started_together_never_deadlock()
    {
        var (admin, _, shiftId) = await ScratchDb.SeedOpenShiftAsync(1000m);
        var productId = await ScratchDb.SeedProductAsync(admin, 10m, stock: 0);
        const string supplier = "مورد ترتيب الأقفال";

        // A credit receipt is what puts a balance on the supplier's account, so a payment is allowed at all.
        await using (var seed = ScratchDb.NewContext())
        {
            var receipts = new StockReceiptHandler(
                new StockReceiptRepository(seed), new ProductRepository(seed), new ShiftRepository(seed),
                new UnitOfWork(seed), new AuditTrail(seed), StockGates.For(seed), new SqlWriteTransaction(seed));
            var credit = await receipts.CreateAsync(new CreateReceiptCommand(
                shiftId, admin, supplier, new[] { new ReceiptLineInput(productId, 40m, 100m, null) },
                IdempotencyKey: NewKey("t12-credit"), PaymentTerms: StockReceiptPaymentTerms.OnCredit));
            Assert.True(credit.IsSuccess, credit.Error);
        }

        await CloseShiftAsync(shiftId, 1000m);

        var outcomes = new ConcurrentBag<string>();
        var deadlocks = new ConcurrentBag<string>();

        for (var round = 0; round < 5; round++)
        {
            var n = round;

            async Task ReceiptAsync()
            {
                await using var db = ScratchDb.NewContext();
                var handler = new StockReceiptHandler(
                    new StockReceiptRepository(db), new ProductRepository(db), new ShiftRepository(db),
                    new UnitOfWork(db), new AuditTrail(db), StockGates.For(db), new SqlWriteTransaction(db), treasury: TreasuryFor(db));
                try
                {
                    var result = await handler.CreateAsync(new CreateReceiptCommand(
                        shiftId, admin, supplier, new[] { new ReceiptLineInput(productId, 1m, 100m, null) },
                        IdempotencyKey: NewKey($"t12-r{n}"), PaymentTerms: StockReceiptPaymentTerms.PaidFromTreasury));
                    outcomes.Add(result.IsSuccess ? $"r{n} receipt: paid {result.Value!.TotalCost}" : $"r{n} receipt: refused {result.Error}");
                }
                catch (Exception exception)
                {
                    outcomes.Add($"r{n} receipt: threw {exception.GetType().Name}");
                    if (IsDeadlock(exception)) deadlocks.Add($"r{n} receipt: {exception.GetType().Name}");
                }
            }

            async Task PaymentAsync()
            {
                await using var db = ScratchDb.NewContext();
                var handler = new SupplierPaymentsHandler(
                    new MoneyLedgerRepository(db), new ShiftRepository(db), new UnitOfWork(db), new AuditTrail(db), TreasuryFor(db), writeTransaction: new SqlWriteTransaction(db));
                try
                {
                    var result = await handler.RecordAsync(new RecordSupplierPaymentCommand(
                        admin, supplier, 100m, DateTimeOffset.UtcNow, MoneySource.Treasury, null, null,
                        "CI: ترتيب الأقفال", NewKey($"t12-p{n}")));
                    outcomes.Add(result.IsSuccess ? $"r{n} payment: paid {result.Value!.Amount}" : $"r{n} payment: refused {result.Error}");
                }
                catch (Exception exception)
                {
                    outcomes.Add($"r{n} payment: threw {exception.GetType().Name}");
                    if (IsDeadlock(exception)) deadlocks.Add($"r{n} payment: {exception.GetType().Name}");
                }
            }

            await RunBothAsync(ReceiptAsync, PaymentAsync);
        }

        PrintOutcomes(outcomes);

        await using var check = ScratchDb.NewContext();
        var taken = await check.Set<TreasuryDrawPart>().AsNoTracking()
            .Where(p => p.ShiftId == shiftId && !p.ShiftWasOpen)
            .SumAsync(p => (decimal?)p.Amount) ?? 0m;
        _output.WriteLine($"taken from the closed drawer: {taken}");

        Assert.Empty(deadlocks);
        Assert.Contains(outcomes, o => o.Contains("paid", StringComparison.Ordinal));
        Assert.True(taken <= 1000m, $"the drawer held 1000 and {taken} was taken out of it");
    }

    // ---------------------------------------------------------------------------------------------------------------
    // T13 - four different money paths in one storm: collection, expense, treasury receipt, supplier payment.
    // Every one of them takes the same four locks in the same order, so a storm of different paths must end with
    // refusals or successes and never with a deadlock or a drawer that went below zero.
    // ---------------------------------------------------------------------------------------------------------------

    [ScratchFact]
    public async Task T13_four_money_paths_started_together_never_deadlock_or_overdraw()
    {
        var (admin, _, shiftId) = await ScratchDb.SeedOpenShiftAsync(1000m);
        var productId = await ScratchDb.SeedProductAsync(admin, 10m, stock: 0);
        const string supplier = "مورد العاصفة";

        await using (var seed = ScratchDb.NewContext())
        {
            var receipts = new StockReceiptHandler(
                new StockReceiptRepository(seed), new ProductRepository(seed), new ShiftRepository(seed),
                new UnitOfWork(seed), new AuditTrail(seed), StockGates.For(seed), new SqlWriteTransaction(seed));
            var credit = await receipts.CreateAsync(new CreateReceiptCommand(
                shiftId, admin, supplier, new[] { new ReceiptLineInput(productId, 40m, 100m, null) },
                IdempotencyKey: NewKey("t13-credit"), PaymentTerms: StockReceiptPaymentTerms.OnCredit));
            Assert.True(credit.IsSuccess, credit.Error);
        }

        await CloseShiftAsync(shiftId, 1000m);

        var outcomes = new ConcurrentBag<string>();
        var deadlocks = new ConcurrentBag<string>();

        for (var round = 0; round < 3; round++)
        {
            var n = round;

            async Task CollectAsync()
            {
                await using var db = ScratchDb.NewContext();
                try
                {
                    var result = await TreasuryFor(db).CollectAsync(new CollectFromTreasuryCommand(admin, 100m, "CI: عاصفة تحصيل", NewKey($"t13-c{n}")));
                    outcomes.Add(result.IsSuccess ? $"r{n} collect: took {result.Value!.Amount}" : $"r{n} collect: refused {result.Error}");
                }
                catch (Exception exception)
                {
                    outcomes.Add($"r{n} collect: threw {exception.GetType().Name}");
                    if (IsDeadlock(exception)) deadlocks.Add($"r{n} collect: {exception.GetType().Name}");
                }
            }

            async Task ExpenseAsync()
            {
                await using var db = ScratchDb.NewContext();
                var handler = new ExpensesHandler(
                    new MoneyLedgerRepository(db), new ShiftRepository(db), new UnitOfWork(db), new AuditTrail(db),
                    new AdminPayableStore(db), TreasuryFor(db), writeTransaction: new SqlWriteTransaction(db));
                try
                {
                    var result = await handler.RecordAsync(new RecordExpenseEntryCommand(
                        admin, "كهرباء", 100m, DateTimeOffset.UtcNow, MoneySource.Treasury, null, "CI: عاصفة مصروف", NewKey($"t13-e{n}")));
                    outcomes.Add(result.IsSuccess ? $"r{n} expense: recorded {result.Value!.Amount}" : $"r{n} expense: refused {result.Error}");
                }
                catch (Exception exception)
                {
                    outcomes.Add($"r{n} expense: threw {exception.GetType().Name}");
                    if (IsDeadlock(exception)) deadlocks.Add($"r{n} expense: {exception.GetType().Name}");
                }
            }

            async Task ReceiptAsync()
            {
                await using var db = ScratchDb.NewContext();
                var handler = new StockReceiptHandler(
                    new StockReceiptRepository(db), new ProductRepository(db), new ShiftRepository(db),
                    new UnitOfWork(db), new AuditTrail(db), StockGates.For(db), new SqlWriteTransaction(db), treasury: TreasuryFor(db));
                try
                {
                    var result = await handler.CreateAsync(new CreateReceiptCommand(
                        shiftId, admin, supplier, new[] { new ReceiptLineInput(productId, 1m, 100m, null) },
                        IdempotencyKey: NewKey($"t13-r{n}"), PaymentTerms: StockReceiptPaymentTerms.PaidFromTreasury));
                    outcomes.Add(result.IsSuccess ? $"r{n} receipt: paid {result.Value!.TotalCost}" : $"r{n} receipt: refused {result.Error}");
                }
                catch (Exception exception)
                {
                    outcomes.Add($"r{n} receipt: threw {exception.GetType().Name}");
                    if (IsDeadlock(exception)) deadlocks.Add($"r{n} receipt: {exception.GetType().Name}");
                }
            }

            async Task PaymentAsync()
            {
                await using var db = ScratchDb.NewContext();
                var handler = new SupplierPaymentsHandler(
                    new MoneyLedgerRepository(db), new ShiftRepository(db), new UnitOfWork(db), new AuditTrail(db), TreasuryFor(db), writeTransaction: new SqlWriteTransaction(db));
                try
                {
                    var result = await handler.RecordAsync(new RecordSupplierPaymentCommand(
                        admin, supplier, 100m, DateTimeOffset.UtcNow, MoneySource.Treasury, null, null,
                        "CI: عاصفة دفع", NewKey($"t13-p{n}")));
                    outcomes.Add(result.IsSuccess ? $"r{n} payment: paid {result.Value!.Amount}" : $"r{n} payment: refused {result.Error}");
                }
                catch (Exception exception)
                {
                    outcomes.Add($"r{n} payment: threw {exception.GetType().Name}");
                    if (IsDeadlock(exception)) deadlocks.Add($"r{n} payment: {exception.GetType().Name}");
                }
            }

            await RunTogetherAsync(CollectAsync, ExpenseAsync, ReceiptAsync, PaymentAsync);
        }

        PrintOutcomes(outcomes);

        await using var check = ScratchDb.NewContext();
        var taken = await check.Set<TreasuryDrawPart>().AsNoTracking()
            .Where(p => p.ShiftId == shiftId && !p.ShiftWasOpen)
            .SumAsync(p => (decimal?)p.Amount) ?? 0m;
        _output.WriteLine($"taken from the closed drawer: {taken}");

        Assert.Empty(deadlocks);
        Assert.Contains(outcomes, o => o.Contains("took", StringComparison.Ordinal) || o.Contains("paid", StringComparison.Ordinal) || o.Contains("recorded", StringComparison.Ordinal));
        Assert.True(taken <= 1000m, $"the drawer held 1000 and {taken} was taken out of it");
    }

    /// <summary>A deadlock reaches a caller either as the retryable app-lock victim or as SQL Server error 1205 inside a
    /// database exception. Both mean the same thing here: the lock order was not one order.</summary>
    private static bool IsDeadlock(Exception exception)
        => exception.GetType().Name.Contains("Deadlock", StringComparison.Ordinal)
           || exception.ToString().Contains("1205", StringComparison.Ordinal)
           || exception.ToString().Contains("deadlock", StringComparison.OrdinalIgnoreCase);

    /// <summary>Starts every call in the same instant and waits for all of them, the way a storm of tills would.</summary>
    private static async Task RunTogetherAsync(params Func<Task>[] calls)
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task Wrap(Func<Task> work)
        {
            await gate.Task;
            await work();
        }

        var running = calls.Select(Wrap).ToArray();
        gate.SetResult();
        await Task.WhenAll(running);
    }
}
