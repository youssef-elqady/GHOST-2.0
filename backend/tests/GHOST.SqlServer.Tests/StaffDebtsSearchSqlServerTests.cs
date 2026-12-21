using GHOST.Application.Debts;
using GHOST.Domain.Entities;
using GHOST.Infrastructure.Persistence.Repositories;
using Microsoft.EntityFrameworkCore;

namespace GHOST.SqlServer.Tests;

/// <summary>
/// The cashier's name search on a real SQL Server (CI scratch database only), because the rule lives in the query: the name
/// must be a whole word of the stored folded name, the people who owe are decided before the cap applies, and none of that is
/// proven by the in-memory provider. LIKE, collation and the folded column are the SQL Server's own behaviour here.
/// </summary>
public sealed class StaffDebtsSearchSqlServerTests : IAsyncLifetime
{
    public Task InitializeAsync() => ScratchDb.EnterAsync();
    public Task DisposeAsync() => ScratchDb.LeaveAsync();

    [ScratchFact]
    public async Task The_name_must_be_a_whole_word_and_folding_still_reaches_the_stored_name()
    {
        var (admin, _, shiftId) = await ScratchDb.SeedOpenShiftAsync();
        var productId = await ScratchDb.SeedProductAsync(admin, 100m, stock: 10);
        // A word no other scenario in this database carries, so the answer can only be these two people.
        var token = "ز" + Guid.NewGuid().ToString("N")[..8];

        Guid lastWord;
        Guid firstWord;
        await using (var db = ScratchDb.NewContext())
        {
            var shift = await new ShiftRepository(db).GetWithCashAsync(shiftId);
            var product = await db.Products.SingleAsync(p => p.Id == productId);
            var trailing = Customer.Create($"{token} رضا", null, admin);
            var leading = Customer.Create($"أحمد {token}", null, admin);
            db.Customers.AddRange(trailing, leading);
            db.Sales.Add(Sale.CheckoutCash(shift!, admin, "GS-CI-N1-" + Guid.NewGuid().ToString("N")[..6],
                new[] { new Sale.ProductLine(product, 1m) }, null, null, "ci-n1a-" + Guid.NewGuid(), 40m, trailing.Name,
                customerId: trailing.Id, allowDebt: true));
            db.Sales.Add(Sale.CheckoutCash(shift!, admin, "GS-CI-N2-" + Guid.NewGuid().ToString("N")[..6],
                new[] { new Sale.ProductLine(product, 1m) }, null, null, "ci-n1b-" + Guid.NewGuid(), 40m, leading.Name,
                customerId: leading.Id, allowDebt: true));
            await db.SaveChangesAsync();
            lastWord = trailing.Id;
            firstWord = leading.Id;
        }

        await using (var db = ScratchDb.NewContext())
        {
            var store = new StaffDebtStore(db);

            // The word answers both people, wherever it sits in the name.
            var word = await store.ListOpenAsync(token);
            Assert.Equal(2, word.Count);
            Assert.Contains(word, d => d.CustomerId == lastWord);
            Assert.Contains(word, d => d.CustomerId == firstWord);

            // A piece of the word and a single letter are not a name: they answer nobody, on this server's collation too.
            Assert.Empty(await store.ListOpenAsync(token[..^1]));
            Assert.Empty(await store.ListOpenAsync(token[..1]));

            // The query's wildcards are not a name: on this server "%" in a LIKE pattern would answer every two-word name.
            Assert.Empty(await store.ListOpenAsync("%"));
            Assert.Empty(await store.ListOpenAsync("_"));

            // The stored name carries أ and the cashier types ا: the fold is what makes them the same person.
            var folded = await store.ListOpenAsync("احمد " + token);
            Assert.Equal(firstWord, Assert.Single(folded).CustomerId);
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
