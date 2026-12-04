using GHOST.Domain.Common;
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
    public async Task A_typed_name_never_attaches_to_a_customer_with_the_same_text()
    {
        // Youssef, 4 Dec 2026 (P2-8): a hand-typed debt name attaches to a customer record ONLY when the customer was
        // picked from the list. A free-typed name is its own balance, even when the text matches a customer exactly.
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
        // Typed by hand with the same text as the customer, and no customer picked.
        await db.Set<ManualDebt>().AddAsync(ManualDebt.Create("سامي فتحي", null, null, 40m, "سلفة", Admin));
        await db.SaveChangesAsync();

        var people = await new PeopleDebtQueries(db).ListAsync(null);

        Assert.Equal(2, people.Count);
        var picked = people.Single(p => p.Key.StartsWith("customer:"));
        Assert.Equal(sale.DebtAmount, picked.Total);
        var typed = people.Single(p => p.Key == "name:سامي فتحي");
        Assert.Equal(40m, typed.Total);
        Assert.Single(typed.Sources);
    }

    [Fact]
    public async Task Two_typed_entries_of_the_same_folded_name_are_one_balance()
    {
        // The other half of P2-8: folding still groups typed names, so a second hand-written debt for the same person is
        // one balance and not two look-alikes.
        var options = NewDatabase();
        await using var db = new GHOSTDbContext(options);
        await db.Set<ManualDebt>().AddRangeAsync(
            ManualDebt.Create("سامي فتحي", null, null, 40m, "سلفة", Admin),
            ManualDebt.Create("سامى فتحى", null, null, 25m, "سلفة تانية", Admin));
        await db.SaveChangesAsync();

        var person = Assert.Single(await new PeopleDebtQueries(db).ListAsync(null));

        Assert.Equal(65m, person.Total);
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

    // Reviewer round 5, 4 Dec 2026 (P2): a sale refunded inside the five-minute window kept its debt rows, because the
    // query filtered on the amount and never on the status. The person stayed in the people-debt list and the oldest-first
    // payment tried to pay a cancelled debt, which the handler refuses, so the whole person payment rolled back.
    private static async Task<Guid> AddRefundedDebtSale(GHOSTDbContext db, Guid customerId, decimal total, decimal received)
    {
        var day = new BusinessDay(new DateOnly(2026, 12, 4));
        var shift = day.OpenShift(Admin, 500m);
        await db.BusinessDays.AddAsync(day);
        var cola = Product.CreateActive("Cola", null, null, "Drinks", "can", total, Admin);
        cola.ApplyMovement(StockMovementType.Purchase, 10, Admin, "seed", unitCost: 1m);
        await db.Products.AddAsync(cola);
        await db.SaveChangesAsync();

        var sale = Sale.CheckoutCash(shift, Admin, "GS-R5-0001", new[] { new Sale.ProductLine(cola, 1) }, null, null, null,
            amountReceived: received, debtCustomerName: "رضا", customerId: customerId, allowDebt: true);
        // The refund of the unpaid part: the debt is cancelled, the status is the only thing that says so.
        sale.RefundAll(Admin, "غلط في الفاتورة", false, shift, new Dictionary<Guid, Product> { [cola.Id] = cola });
        await db.Sales.AddAsync(sale);
        await db.SaveChangesAsync();
        return sale.Id;
    }

    [Fact]
    public async Task A_refunded_sale_is_not_a_debt_any_more()
    {
        var options = NewDatabase();
        await using var db = new GHOSTDbContext(options);
        var customerId = await AddCustomer(db, "رضا");
        await AddRefundedDebtSale(db, customerId, 100m, 40m);
        await db.Set<ManualDebt>().AddAsync(ManualDebt.Create("رضا", customerId, null, 25m, "دين يدوي", Admin));
        await db.SaveChangesAsync();

        var people = await new PeopleDebtQueries(db).ListAsync(null);

        var person = Assert.Single(people);
        Assert.Equal(25m, person.Total);
        Assert.DoesNotContain(person.Sources, s => s.Kind == "Invoice");
    }
}
