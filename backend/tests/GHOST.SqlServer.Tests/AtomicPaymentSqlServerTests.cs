using GHOST.Application.Abstractions.Persistence;
using GHOST.Application.Customers;
using GHOST.Application.Debts;
using GHOST.Domain.Entities;
using GHOST.Infrastructure.Persistence;
using GHOST.Infrastructure.Persistence.Repositories;
using Microsoft.EntityFrameworkCore;

namespace GHOST.SqlServer.Tests;

/// <summary>
/// Review P1-4 on a real SQL Server (CI scratch database only). A person payment is split over several sources, and each
/// slice used to save itself: when a later slice was refused, the money already applied stayed applied and a retry with the
/// same key answered "paid 0" while the rest of the balance never moved. The rollback can only be proven here - the
/// in-memory provider used by the unit tests has no transactions at all.
/// </summary>
public sealed class AtomicPaymentSqlServerTests : IAsyncLifetime
{
    public Task InitializeAsync() => ScratchDb.EnterAsync();
    public Task DisposeAsync() => ScratchDb.LeaveAsync();

    [ScratchFact]
    public async Task Rows_saved_inside_a_failed_unit_of_work_are_not_persisted()
    {
        var (admin, _, _) = await ScratchDb.SeedOpenShiftAsync();
        // The name is unique to this test: the scratch database is shared with the other tests in the suite, and the
        // commit control below writes a row of its own, so the read must be able to tell them apart.
        var name = "تراجع_" + Guid.NewGuid().ToString("N")[..10];

        await using (var db = ScratchDb.NewContext())
        {
            var unit = new UnitOfWork(db);
            var rolledBack = await unit.InTransactionAsync<bool>(async ct =>
            {
                await db.Set<ManualDebt>().AddAsync(ManualDebt.Create(name, null, null, 40m, "اختبار", admin), ct);
                await db.SaveChangesAsync(ct);
                return (false, true); // the work says: do not keep any of this
            }, CancellationToken.None);
            Assert.False(rolledBack.Commit);
        }

        await using var read = ScratchDb.NewContext();
        Assert.Empty(await read.Set<ManualDebt>().Where(d => d.DebtorName == name).ToListAsync());
    }

    [ScratchFact]
    public async Task A_committed_unit_of_work_keeps_what_it_wrote()
    {
        // The positive control for the test above: the same code path, told to commit, keeps the row.
        var (admin, _, _) = await ScratchDb.SeedOpenShiftAsync();
        var name = "مثبت_" + Guid.NewGuid().ToString("N")[..6];

        await using (var db = ScratchDb.NewContext())
        {
            var unit = new UnitOfWork(db);
            var committed = await unit.InTransactionAsync<bool>(async ct =>
            {
                await db.Set<ManualDebt>().AddAsync(ManualDebt.Create(name, null, null, 40m, "اختبار", admin), ct);
                await db.SaveChangesAsync(ct);
                return (true, true);
            }, CancellationToken.None);
            Assert.True(committed.Commit);
        }

        await using var read = ScratchDb.NewContext();
        Assert.Single(await read.Set<ManualDebt>().Where(d => d.DebtorName == name).ToListAsync());
    }

    [ScratchFact]
    public async Task Two_person_payments_racing_for_one_balance_never_leave_a_half_paid_person()
    {
        // The exact shape of the review defect: one payment, two sources. Two admins tap at the same moment. The money that
        // lands must be exactly the money one payment reported, and the person must never end up with a slice committed by a
        // payment that was refused as a whole.
        var (admin, _, _) = await ScratchDb.SeedOpenShiftAsync();
        var person = "سباق_" + Guid.NewGuid().ToString("N")[..6];
        var firstAmount = 30m + Random.Shared.Next(1, 40);
        var secondAmount = 50m + Random.Shared.Next(1, 40);
        var total = firstAmount + secondAmount;
        Guid firstId;
        await using (var db = ScratchDb.NewContext())
        {
            var older = ManualDebt.Create(person, null, null, firstAmount, "سلفة", admin);
            await db.Set<ManualDebt>().AddAsync(older);
            await db.SaveChangesAsync();
            firstId = older.Id;
            await Task.Delay(10);
            await db.Set<ManualDebt>().AddAsync(ManualDebt.Create(person, null, null, secondAmount, "سلفة تانية", admin));
            await db.SaveChangesAsync();
        }

        var key = "name:" + person;
        async Task<(bool Ok, decimal Paid)> Pay(string idempotencyKey)
        {
            await using var db = ScratchDb.NewContext();
            var handler = new PeopleDebtPaymentHandler(
                new PeopleDebtQueries(db),
                new DebtsHandler(new DebtStore(db), new ShiftRepository(db), new UnitOfWork(db), new AuditTrail(db)),
                new ManualDebtsHandler(new ManualDebtRepository(db), new ShiftRepository(db), new UnitOfWork(db), new AuditTrail(db), new CustomerStore(db), new WorkerStore(db), new TreasuryRepository(db)),
                new UnitOfWork(db));
            try
            {
                var result = await handler.PayAsync(new PayPersonDebtCommand(key, total, admin, null, idempotencyKey));
                return (result.IsSuccess, result.IsSuccess ? result.Value!.Paid : 0m);
            }
            catch (Exception) { return (false, 0m); }
        }

        var results = await Task.WhenAll(Pay("ci-race-a-" + Guid.NewGuid().ToString("N")[..6]), Pay("ci-race-b-" + Guid.NewGuid().ToString("N")[..6]));

        var reported = results.Where(r => r.Ok).Sum(r => r.Paid);
        await using var read = ScratchDb.NewContext();
        var settled = await read.Set<ManualDebtSettlement>().Where(s => s.DebtId == firstId).SumAsync(s => (decimal?)s.Amount) ?? 0m;
        var personRows = await read.Set<ManualDebt>().Where(d => d.DebtorName == person).ToListAsync();
        var stillOwed = personRows.Sum(d => d.Amount) - (await read.Set<ManualDebtSettlement>().Where(s => personRows.Select(r => r.Id).Contains(s.DebtId)).SumAsync(s => (decimal?)s.Amount) ?? 0m);

        // Every pound that was reported paid is on a source, and nothing beyond it: no orphan slice from a refused payment.
        Assert.True(stillOwed >= 0m, "the person can never owe less than nothing");
        Assert.Equal(reported, total - stillOwed);
        // the older source is cleared first, so what it holds is the payment capped at its own amount
        Assert.Equal(Math.Min(firstAmount, reported), settled);
    }
}
