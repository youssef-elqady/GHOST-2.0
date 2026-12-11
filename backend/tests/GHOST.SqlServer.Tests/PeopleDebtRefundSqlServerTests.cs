using GHOST.Application.Debts;
using GHOST.Domain.Entities;
using GHOST.Infrastructure.Persistence;
using GHOST.Infrastructure.Persistence.Repositories;
using Microsoft.EntityFrameworkCore;

namespace GHOST.SqlServer.Tests;

/// <summary>
/// Reviewer round 5 (P2) on a real SQL Server (CI scratch database only). A sale refunded inside the five-minute window kept
/// its debt columns, so the people-debt query listed it, the oldest-first slice tried to pay a cancelled debt, and the whole
/// person payment rolled back. The query has to exclude refunded sales in SQL, not only in the in-memory provider.
/// </summary>
public sealed class PeopleDebtRefundSqlServerTests : IAsyncLifetime
{
    public Task InitializeAsync() => ScratchDb.EnterAsync();
    public Task DisposeAsync() => ScratchDb.LeaveAsync();

    [ScratchFact]
    public async Task A_refunded_sale_is_not_in_the_people_debt_list_and_does_not_block_a_person_payment()
    {
        var (admin, _, shiftId) = await ScratchDb.SeedOpenShiftAsync();
        var productId = await ScratchDb.SeedProductAsync(admin, 100m, stock: 10);
        var name = "استرداد_" + Guid.NewGuid().ToString("N")[..10];

        // The refunded sale first, so the oldest-first slice would reach it before the manual debt.
        await using (var db = ScratchDb.NewContext())
        {
            var shift = await new ShiftRepository(db).GetWithCashAsync(shiftId);
            var product = await db.Products.SingleAsync(p => p.Id == productId);
            var sale = Sale.CheckoutCash(shift!, admin, "GS-CI-R5-" + Guid.NewGuid().ToString("N")[..6],
                new[] { new Sale.ProductLine(product, 1m) }, null, null, "ci-r5-" + Guid.NewGuid(), 40m, name, allowDebt: true);
            db.Sales.Add(sale);
            await db.SaveChangesAsync();
            sale.RefundAll(admin, "اختبار", false, shift!, new Dictionary<Guid, Product> { [product.Id] = product });
            await db.SaveChangesAsync();
            await Task.Delay(20);
            await db.Set<ManualDebt>().AddAsync(ManualDebt.Create(name, null, null, 25m, "دين يدوي", admin));
            await db.SaveChangesAsync();
        }

        await using (var db = ScratchDb.NewContext())
        {
            var people = await new PeopleDebtQueries(db).ListAsync(null);
            var person = Assert.Single(people.Where(p => p.Name == name));
            Assert.Equal(25m, person.Total);
            Assert.DoesNotContain(person.Sources, s => s.Kind == "Invoice");
        }

        // Paying 10 for this person must succeed against the manual debt, not fail on the refunded one.
        await using (var db = ScratchDb.NewContext())
        {
            var handler = new PeopleDebtPaymentHandler(
                new PeopleDebtQueries(db),
                new DebtsHandler(new DebtStore(db), new ShiftRepository(db), new UnitOfWork(db), new AuditTrail(db)),
                new ManualDebtsHandler(new ManualDebtRepository(db), new ShiftRepository(db), new UnitOfWork(db), new AuditTrail(db), new CustomerStore(db), new WorkerStore(db), new TreasuryRepository(db)),
                new UnitOfWork(db));
            var people = await new PeopleDebtQueries(db).ListAsync(null);
            var person = Assert.Single(people.Where(p => p.Name == name));
            var result = await handler.PayAsync(new PayPersonDebtCommand(person.Key, 10m, admin, null, "ci-r5-pay-" + Guid.NewGuid()));
            Assert.True(result.IsSuccess, result.Error);
        }
    }
}
