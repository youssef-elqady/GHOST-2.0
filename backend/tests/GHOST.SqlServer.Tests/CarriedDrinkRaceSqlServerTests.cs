using GHOST.Application.Sales;
using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Infrastructure.Persistence;
using GHOST.Infrastructure.Persistence.Repositories;
using Microsoft.EntityFrameworkCore;

namespace GHOST.SqlServer.Tests;

/// <summary>
/// Two tills charging the same carried drink at the same moment, on a real SQL Server (owner, 7 Dec 2026, and the audit's
/// own caveat: the guard is a re-read, which is an argument until something executes it).
///
/// What has to hold: the drink is charged once. One checkout wins, the other does not produce a second invoice, and the
/// product's stock moves exactly one unit. The handler is built the way production builds it, with SqlWriteTransaction,
/// because that is what serialises the two tills on the Shift row - with the no-op transaction this test would race on
/// stock and prove nothing about carried drinks.
///
/// Which mechanism stops the loser is recorded rather than asserted, because it can legitimately be either: the guard's
/// refusal once the winner has marked the item settled, or a deadlock the caller is expected to retry. The invariant is
/// what this pins.
/// </summary>
public sealed class CarriedDrinkRaceSqlServerTests : IAsyncLifetime
{
    private readonly Xunit.Abstractions.ITestOutputHelper _output;
    public CarriedDrinkRaceSqlServerTests(Xunit.Abstractions.ITestOutputHelper output) => _output = output;
    public Task InitializeAsync() => ScratchDb.EnterAsync();
    public Task DisposeAsync() => ScratchDb.LeaveAsync();

    private static SaleHandler NewHandler(GHOSTDbContext db) => new(
        new SaleRepository(db), new ProductRepository(db), new ShiftRepository(db), new SessionRepository(db),
        new UnitOfWork(db), new AuditTrail(db), StockGates.For(db), sessionItems: new SessionItemRepository(db),
        writeTransaction: new SqlWriteTransaction(db));

    [ScratchFact]
    public async Task Two_tills_charging_one_carried_drink_charge_it_once()
    {
        var (admin, staff, shiftId) = await ScratchDb.SeedOpenShiftAsync();
        var productId = await ScratchDb.SeedProductAsync(admin, 25m, stock: 10);
        Guid itemId;

        await using (var seed = ScratchDb.NewContext())
        {
            var device = new Device("جهاز ١", "بلايستيشن");
            seed.Devices.Add(device);
            var session = new Session(shiftId, device.Id, PlayType.Single, 50m);
            session.CancelSession(shiftId, "اختبار سباق المشروب");
            seed.Sessions.Add(session);
            var carried = new SessionItem(session.Id, productId, 1m, staff);
            seed.SessionItems.Add(carried);
            await seed.SaveChangesAsync();
            itemId = carried.Id;
        }

        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var outcomes = new System.Collections.Concurrent.ConcurrentBag<string>();

        async Task<(bool Succeeded, string Detail)> CheckoutAsync(string key)
        {
            await using var db = ScratchDb.NewContext();
            var handler = NewHandler(db);
            await gate.Task;
            try
            {
                var result = await handler.CheckoutCashAsync(new CheckoutCommand(
                    shiftId, staff, false, new[] { new SaleLineInput(productId, 1m) }, null, null, key,
                    CarriedItemIds: new[] { itemId }));
                var detail = result.IsSuccess ? "succeeded" : "refused: " + result.Error;
                outcomes.Add(detail);
                return (result.IsSuccess, detail);
            }
            catch (Exception exception)
            {
                var detail = "threw: " + exception.GetType().Name + ": " + exception.Message;
                outcomes.Add(detail);
                return (false, detail);
            }
        }

        var calls = new[] { CheckoutAsync("carried-race-a-" + Guid.NewGuid()), CheckoutAsync("carried-race-b-" + Guid.NewGuid()) };
        gate.SetResult();
        var results = await Task.WhenAll(calls);

        foreach (var outcome in outcomes)
            _output.WriteLine("outcome: " + outcome);

        Assert.Equal(1, results.Count(r => r.Succeeded));

        await using var check = ScratchDb.NewContext();
        var sales = await check.Sales.CountAsync(s => s.ShiftId == shiftId);
        var item = await check.SessionItems.AsNoTracking().SingleAsync(i => i.Id == itemId);
        var product = await check.Products.AsNoTracking().SingleAsync(p => p.Id == productId);
        // The seed put the starting stock in with a Purchase movement, so the count is the sale-side rows only: the
        // question is whether the drink left the shelf once, not how the shelf was stocked.
        var movements = await check.StockMovements
            .Where(m => m.ProductId == productId && m.Type == GHOST.Domain.Enums.StockMovementType.Sale)
            .ToListAsync();
        _output.WriteLine($"sales: {sales}, item settled: {item.IsRemoved}, stock: {product.StockQuantity}, sale movements: {movements.Count}");

        Assert.Equal(1, sales);                 // one invoice, never two
        Assert.True(item.IsRemoved);            // the drink is settled, so it cannot be charged again
        Assert.Equal(9m, product.StockQuantity); // exactly one unit left the shelf
        Assert.Equal(1, movements.Count);        // and exactly one sale movement wrote it
        Assert.Equal(-1m, movements[0].QtyDelta);
    }
}
