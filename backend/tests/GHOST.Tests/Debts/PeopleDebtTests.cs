using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace GHOST.Tests.Debts;

/// <summary>
/// One person, one total (owner, 3 Dec 23:36): رضا owed 25 from a shift and 100 the admin added by hand, and he wants a
/// single line of 125 with the breakdown under it. Nothing is merged or deleted; the total is computed over the sources.
/// </summary>
public sealed class PeopleDebtTests
{
    private static readonly Guid Admin = Guid.NewGuid();

    private static DbContextOptions<GHOSTDbContext> NewDatabase()
        => new DbContextOptionsBuilder<GHOSTDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString("N")).Options;

    private static async Task<Guid> AddCustomer(GHOSTDbContext db, string name)
    {
        var customer = Customer.Create(name, null, Admin);
        await db.Customers.AddAsync(customer);
        await db.SaveChangesAsync();
        return customer.Id;
    }

    [Fact]
    public async Task Two_sources_for_one_customer_show_as_one_person_with_the_breakdown()
    {
        var options = NewDatabase();
        await using var db = new GHOSTDbContext(options);
        var customerId = await AddCustomer(db, "رضا");
        await db.Set<ManualDebt>().AddRangeAsync(
            ManualDebt.Create("رضا", customerId, null, 25m, "عجز شيفت", Admin),
            ManualDebt.Create("رضا", customerId, null, 100m, "دين يدوي", Admin));
        await db.SaveChangesAsync();

        var people = await new PeopleDebtQueries(db).ListAsync(null);

        var person = Assert.Single(people);
        Assert.Equal(125m, person.Total);
        Assert.Equal(125m, person.Remaining);
        Assert.Equal(0m, person.Paid);
        Assert.Equal(2, person.Sources.Count);
        Assert.Contains(person.Sources, s => s.Label == "عجز شيفت" && s.Amount == 25m);
        Assert.Contains(person.Sources, s => s.Label == "دين يدوي" && s.Amount == 100m);
        Assert.StartsWith("customer:", person.Key);
    }

    [Fact]
    public async Task A_paid_part_of_one_source_stays_traceable_and_lowers_the_person_total()
    {
        var options = NewDatabase();
        await using var db = new GHOSTDbContext(options);
        var customerId = await AddCustomer(db, "رضا");
        var shiftDebt = ManualDebt.Create("رضا", customerId, null, 25m, "عجز شيفت", Admin);
        var day = new BusinessDay(new DateOnly(2026, 12, 3));
        var shift = day.OpenShift(Admin, 500m);
        shiftDebt.Settle(10m, shift.Id, Admin, null, null);
        await db.BusinessDays.AddAsync(day);
        await db.Set<ManualDebt>().AddRangeAsync(shiftDebt, ManualDebt.Create("رضا", customerId, null, 100m, "دين يدوي", Admin));
        await db.SaveChangesAsync();

        var person = Assert.Single(await new PeopleDebtQueries(db).ListAsync(null));

        Assert.Equal(125m, person.Total);
        Assert.Equal(10m, person.Paid);
        Assert.Equal(115m, person.Remaining);
        Assert.Equal(15m, person.Sources.Single(s => s.Label == "عجز شيفت").Remaining);
        Assert.Equal(100m, person.Sources.Single(s => s.Label == "دين يدوي").Remaining);
    }

    [Fact]
    public async Task Two_spellings_of_the_same_free_name_land_on_one_person()
    {
        var options = NewDatabase();
        await using var db = new GHOSTDbContext(options);
        await db.Set<ManualDebt>().AddRangeAsync(
            ManualDebt.Create("أحمد علي", null, null, 40m, "دين", Admin),
            ManualDebt.Create("احمد على", null, null, 60m, "دين تاني", Admin));
        await db.SaveChangesAsync();

        var person = Assert.Single(await new PeopleDebtQueries(db).ListAsync(null));

        Assert.Equal(100m, person.Total);
        Assert.Equal(2, person.Sources.Count);
        Assert.StartsWith("name:", person.Key);
    }

    [Fact]
    public async Task A_settled_debt_is_not_part_of_the_open_total()
    {
        var options = NewDatabase();
        await using var db = new GHOSTDbContext(options);
        var customerId = await AddCustomer(db, "رضا");
        var settled = ManualDebt.Create("رضا", customerId, null, 30m, "قديم", Admin);
        var day = new BusinessDay(new DateOnly(2026, 12, 3));
        settled.Settle(30m, day.OpenShift(Admin, 500m).Id, Admin, null, null);
        await db.BusinessDays.AddAsync(day);
        await db.Set<ManualDebt>().AddRangeAsync(settled, ManualDebt.Create("رضا", customerId, null, 20m, "جديد", Admin));
        await db.SaveChangesAsync();

        var person = Assert.Single(await new PeopleDebtQueries(db).ListAsync(null));

        Assert.Equal(20m, person.Remaining);
        Assert.Single(person.Sources);
        Assert.Equal("جديد", person.Sources[0].Label);
    }

    /// <summary>
    /// zz14 on the browser run: a checkout that names a customer writes the debt under that customer, and a debt the admin
    /// typed by hand with the same name had no customer id, so the same person stood there twice. One name, one person.
    /// </summary>
    [Fact]
    public async Task A_hand_written_debt_joins_the_customer_with_the_same_name()
    {
        var options = NewDatabase();
        await using var db = new GHOSTDbContext(options);
        var customerId = await AddCustomer(db, "سامي فتحي");
        var shift = new BusinessDay(new DateOnly(2026, 12, 3)).OpenShift(Admin, 500m);
        var cola = Product.CreateActive("كولا", null, null, "مشروبات", "علبة", 20m, Admin);
        cola.ApplyMovement(StockMovementType.Purchase, 10m, Admin, "رصيد", unitCost: 5m);
        await db.BusinessDays.AddAsync(new BusinessDay(new DateOnly(2026, 12, 3)));
        var sale = Sale.CheckoutCash(
            shift, Admin, "GS-2026-000004", new[] { new Sale.ProductLine(cola, 2m) }, null, null,
            "k-people", 10m, "سامي فتحي", customerId: customerId, allowDebt: true);
        await db.Sales.AddAsync(sale);
        // Typed by hand, no customer picked, and a different spelling of the same name.
        await db.Set<ManualDebt>().AddAsync(ManualDebt.Create("سامى فتحى", null, null, 40m, "سلفة", Admin));
        await db.SaveChangesAsync();

        var person = Assert.Single(await new PeopleDebtQueries(db).ListAsync(null));

        Assert.StartsWith("customer:", person.Key);
        Assert.Equal(sale.DebtAmount + 40m, person.Total);
        Assert.Equal(2, person.Sources.Count);
    }

    [Fact]
    public async Task Searching_a_name_keeps_only_that_person()
    {
        var options = NewDatabase();
        await using var db = new GHOSTDbContext(options);
        await db.Set<ManualDebt>().AddRangeAsync(
            ManualDebt.Create("رضا", null, null, 25m, "عجز", Admin),
            ManualDebt.Create("محمد روبي", null, null, 9m, "عجز", Admin));
        await db.SaveChangesAsync();

        var people = await new PeopleDebtQueries(db).ListAsync("رضا");

        var person = Assert.Single(people);
        Assert.Equal(25m, person.Remaining);
    }
}
