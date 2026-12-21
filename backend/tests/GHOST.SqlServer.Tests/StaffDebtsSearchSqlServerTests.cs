using GHOST.Application.Debts;
using GHOST.Domain.Entities;
using GHOST.Infrastructure.Persistence.Repositories;
using Microsoft.EntityFrameworkCore;

namespace GHOST.SqlServer.Tests;

/// <summary>
/// The cashier's name search on a real SQL Server (CI scratch database only), because the rule lives in the query: a partial
/// name finds the people it fits, the folded column is what makes أحمد and احمد the same person, the people who owe are
/// decided before the cap applies, and none of that is proven by the in-memory provider. LIKE and collation are this
/// server's own behaviour here.
/// </summary>
public sealed class StaffDebtsSearchSqlServerTests : IAsyncLifetime
{
    public Task InitializeAsync() => ScratchDb.EnterAsync();
    public Task DisposeAsync() => ScratchDb.LeaveAsync();

    [ScratchFact]
    public async Task A_partial_name_finds_the_people_on_sql_server_and_folding_reaches_the_stored_name()
    {
        var (admin, _, shiftId) = await ScratchDb.SeedOpenShiftAsync();
        var productId = await ScratchDb.SeedProductAsync(admin, 100m, stock: 10);
        // A word no other scenario in this database carries, so the answer can only be these people.
        var token = "ز" + Guid.NewGuid().ToString("N")[..8];

        Guid first;
        Guid second;
        Guid folded;
        await using (var db = ScratchDb.NewContext())
        {
            var shift = await new ShiftRepository(db).GetWithCashAsync(shiftId);
            var product = await db.Products.SingleAsync(p => p.Id == productId);
            var one = Customer.Create($"{token} رضا", null, admin);
            var two = Customer.Create($"{token} رضوى", null, admin);
            var hamza = Customer.Create($"أحمد {token}", null, admin);
            db.Customers.AddRange(one, two, hamza);
            var n = 0;
            foreach (var person in new[] { one, two, hamza })
            {
                db.Sales.Add(Sale.CheckoutCash(shift!, admin, $"GS-CI-N{n}-" + Guid.NewGuid().ToString("N")[..6],
                    new[] { new Sale.ProductLine(product, 1m) }, null, null, $"ci-n{n}-" + Guid.NewGuid(), 40m, person.Name,
                    customerId: person.Id, allowDebt: true));
                n++;
            }
            await db.SaveChangesAsync();
            first = one.Id;
            second = two.Id;
            folded = hamza.Id;
        }

        await using (var db = ScratchDb.NewContext())
        {
            var store = new StaffDebtStore(db);

            // The part of the name the two of them share answers both, on this server's own LIKE and collation, and not the
            // person whose name carries the token alone.
            var word = await store.ListOpenAsync(token + " ر");
            Assert.Equal(2, word.Count);
            Assert.Contains(word, d => d.CustomerId == first);
            Assert.Contains(word, d => d.CustomerId == second);

            // A piece of a name is a real question too: the names it fits come back, and the API answers those as names only.
            Assert.Equal(2, (await store.ListOpenAsync(token + " رض")).Count);

            // The stored name carries أ and the cashier types ا: the fold is what makes them the same person.
            var foldedRows = await store.ListOpenAsync("احمد " + token);
            Assert.Equal(folded, Assert.Single(foldedRows).CustomerId);

            // The query's wildcards are not a name: on this server "%" in a LIKE pattern would answer every two-word name.
            Assert.Empty(await store.ListOpenAsync("%"));
            Assert.Empty(await store.ListOpenAsync("_"));
        }
    }

    [ScratchFact]
    public async Task People_who_paid_in_full_do_not_take_the_cap_slots_from_a_debtor()
    {
        var (admin, _, shiftId) = await ScratchDb.SeedOpenShiftAsync();
        var productId = await ScratchDb.SeedProductAsync(admin, 100m, stock: 10);
        var token = "د" + Guid.NewGuid().ToString("N")[..8];

        Guid debtorId;
        await using (var db = ScratchDb.NewContext())
        {
            var shift = await new ShiftRepository(db).GetWithCashAsync(shiftId);
            var product = await db.Products.SingleAsync(p => p.Id == productId);

            // Fifty-one people called by the same name who owe nothing, and one who does, sorting after all of them.
            for (var i = 0; i < 51; i++)
                db.Customers.Add(Customer.Create($"{token} أ{i:00}", null, admin));
            var debtor = Customer.Create($"{token} ي", null, admin);
            db.Customers.Add(debtor);
            db.Sales.Add(Sale.CheckoutCash(shift!, admin, "GS-CI-CAP-" + Guid.NewGuid().ToString("N")[..6],
                new[] { new Sale.ProductLine(product, 1m) }, null, null, "ci-cap-" + Guid.NewGuid(), 40m, debtor.Name,
                customerId: debtor.Id, allowDebt: true));
            await db.SaveChangesAsync();
            debtorId = debtor.Id;
        }

        await using (var db = ScratchDb.NewContext())
        {
            var rows = await new StaffDebtStore(db).ListOpenAsync(token);

            // The cap counts the people who owe, not everyone whose name matches, so the debtor cannot be pushed out by people
            // who have paid.
            var row = Assert.Single(rows);
            Assert.Equal(debtorId, row.CustomerId);
            Assert.Equal(60m, row.Remaining);
        }
    }
}
