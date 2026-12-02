using GHOST.Application.Debts;
using GHOST.Domain.Entities;
using GHOST.Infrastructure.Persistence;
using GHOST.Infrastructure.Persistence.Repositories;
using Microsoft.EntityFrameworkCore;

namespace GHOST.SqlServer.Tests;

/// <summary>Debt payments on a real SQL Server (CI scratch database only): two payments racing for the same remainder.</summary>
public sealed class DebtsSqlServerTests : IAsyncLifetime
{
    public Task InitializeAsync() => ScratchDb.EnterAsync();
    public Task DisposeAsync() => ScratchDb.LeaveAsync();

    [ScratchFact]
    public async Task Two_parallel_payments_of_the_full_remainder_record_exactly_one()
    {
        var (admin, _, shiftId) = await ScratchDb.SeedOpenShiftAsync();
        var productId = await ScratchDb.SeedProductAsync(admin, 50m, stock: 10);
        Guid saleId;
        await using (var db = ScratchDb.NewContext())
        {
            var shift = await new ShiftRepository(db).GetWithCashAsync(shiftId);
            var product = await db.Products.SingleAsync(p => p.Id == productId);
            var sale = Sale.CheckoutCash(shift!, admin, "GS-CI-" + Guid.NewGuid().ToString("N")[..6],
                new[] { new Sale.ProductLine(product, 2m) }, null, null, "ci-debt-" + Guid.NewGuid(), 20m, "عميل اختبار", allowDebt: true);
            db.Sales.Add(sale);
            await db.SaveChangesAsync();
            saleId = sale.Id;
        }

        async Task<bool> Pay(string key)
        {
            await using var db = ScratchDb.NewContext();
            var handler = new DebtsHandler(new DebtStore(db), new ShiftRepository(db), new UnitOfWork(db), new AuditTrail(db));
            try { return (await handler.RecordPaymentAsync(new RecordDebtPaymentCommand(saleId, 80m, admin, null, key))).IsSuccess; }
            catch (Exception) { return false; }
        }

        var results = await Task.WhenAll(Pay("ci-p-" + Guid.NewGuid()), Pay("ci-p-" + Guid.NewGuid()));
        Assert.Equal(1, results.Count(x => x));

        await using var read = ScratchDb.NewContext();
        Assert.Equal(1, await read.DebtPayments.CountAsync(p => p.SaleId == saleId));
        Assert.Equal(80m, (await read.Sales.SingleAsync(s => s.Id == saleId)).DebtPaid);
    }
}
