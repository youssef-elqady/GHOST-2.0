using GHOST.Application.Debts;
using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Infrastructure.Persistence;
using GHOST.Infrastructure.Persistence.Repositories;
using Microsoft.EntityFrameworkCore;

namespace GHOST.Tests.Debts;

/// <summary>
/// The staff view of a debt and the staff settlement of it: who owes, how much is left, and a payment that goes into the
/// cashier's own drawer and clears the oldest invoice first. The cancelled-session drink debt (6 Dec 2026) feeds the same
/// handler, so this file covers the plain path the handler already had, not only the new one.
/// </summary>
public sealed class StaffDebtsHandlerTests
{
    private static readonly Guid Admin = Guid.NewGuid();
    private static readonly Guid Cashier = Guid.NewGuid();

    private static DbContextOptions<GHOSTDbContext> NewDatabase()
        => new DbContextOptionsBuilder<GHOSTDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString("N")).Options;

    private static StaffDebtsHandler Handler(GHOSTDbContext db) => new(
        new StaffDebtStore(db),
        new ShiftRepository(db),
        new UnitOfWork(db),
        new AuditTrail(db));

    /// <summary>A cashier with an open drawer holding 500, one customer, and two invoices that each owe money.</summary>
    private static async Task<(Guid CustomerId, Shift Shift)> Setup(GHOSTDbContext db, decimal first = 60m, decimal second = 40m)
    {
        var customer = Customer.Create("رضا", null, Admin);
        await db.Customers.AddAsync(customer);

        var day = new BusinessDay(new DateOnly(2026, 12, 6));
        var shift = day.OpenShift(Cashier, 500m);
        await db.BusinessDays.AddAsync(day);

        var cola = Product.CreateActive("كولا", null, null, "مشروبات", "علبة", 100m, Admin);
        cola.ApplyMovement(StockMovementType.Purchase, 20m, Admin, "رصيد", unitCost: 1m);

        // Two invoices, each paid in part, so the customer owes on both. The older one is added first.
        var older = Sale.CheckoutCash(shift, Cashier, "GS-1", new[] { new Sale.ProductLine(cola, 1m) }, null, null, "k1",
            amountReceived: 100m - first, debtCustomerName: "رضا", customerId: customer.Id, allowDebt: true);
        await db.Sales.AddAsync(older);
        await db.SaveChangesAsync();
        await Task.Delay(5);
        var newer = Sale.CheckoutCash(shift, Cashier, "GS-2", new[] { new Sale.ProductLine(cola, 1m) }, null, null, "k2",
            amountReceived: 100m - second, debtCustomerName: "رضا", customerId: customer.Id, allowDebt: true);
        await db.Sales.AddAsync(newer);
        await db.SaveChangesAsync();

        return (customer.Id, shift);
    }

    [Fact]
    public async Task The_staff_list_names_who_owes_and_how_much_is_left()
    {
        var options = NewDatabase();
        await using var db = new GHOSTDbContext(options);
        var (customerId, _) = await Setup(db);

        var list = await Handler(db).ListAsync("رضا");

        var row = Assert.Single(list.Items);
        Assert.Equal(customerId, row.CustomerId);
        Assert.Equal("رضا", row.CustomerName);
        Assert.Equal(100m, row.Remaining);
    }

    [Fact]
    public async Task A_payment_goes_into_the_cashiers_drawer_and_clears_the_oldest_invoice_first()
    {
        var options = NewDatabase();
        await using var db = new GHOSTDbContext(options);
        var (customerId, _) = await Setup(db);

        var result = await Handler(db).RecordPaymentAsync(
            new RecordStaffDebtPaymentCommand(customerId, 70m, Cashier, "سداد", "pay-1"));

        Assert.True(result.IsSuccess, result.Error);
        Assert.Equal(30m, result.Value!.Remaining);

        await using var verify = new GHOSTDbContext(options);
        var sales = await verify.Sales.OrderBy(s => s.CreatedAt).ThenBy(s => s.InvoiceNumber).ToListAsync();
        Assert.Equal(0m, sales[0].DebtRemaining);
        Assert.Equal(30m, sales[1].DebtRemaining);

        var payments = await verify.Set<DebtPayment>().ToListAsync();
        Assert.Equal(2, payments.Count);
        Assert.Equal(70m, payments.Sum(p => p.Amount));

        var shift = await verify.Shifts.SingleAsync();
        // 500 opened + 40 and 60 taken on the two part-paid invoices + the 70 the customer just paid.
        Assert.Equal(670m, shift.ExpectedCash);
        Assert.Contains(await verify.CashTransactions.ToListAsync(),
            c => c.Type == CashTransactionType.DebtPayment && c.Amount == 70m);
        Assert.Contains(await verify.AuditLogs.ToListAsync(), a => a.Action == "Debt.StaffPaymentRecorded");
    }

    [Fact]
    public async Task A_payment_larger_than_the_debt_is_refused_and_nothing_moves()
    {
        var options = NewDatabase();
        await using var db = new GHOSTDbContext(options);
        var (customerId, _) = await Setup(db);

        var result = await Handler(db).RecordPaymentAsync(
            new RecordStaffDebtPaymentCommand(customerId, 100.01m, Cashier, null, "pay-2"));

        Assert.False(result.IsSuccess);
        Assert.Contains("more than", result.Error);

        await using var verify = new GHOSTDbContext(options);
        Assert.Empty(await verify.Set<DebtPayment>().ToListAsync());
        Assert.Equal(600m, (await verify.Shifts.SingleAsync()).ExpectedCash);
        Assert.Equal(100m, (await verify.Sales.ToListAsync()).Sum(s => s.DebtRemaining));
    }

    [Fact]
    public async Task A_payment_with_no_open_shift_of_the_cashier_is_refused()
    {
        var options = NewDatabase();
        await using var db = new GHOSTDbContext(options);
        var (customerId, _) = await Setup(db);

        // A staff member with no open shift of their own: the money would have nowhere to land.
        var result = await Handler(db).RecordPaymentAsync(
            new RecordStaffDebtPaymentCommand(customerId, 20m, Guid.NewGuid(), null, "pay-3"));

        Assert.False(result.IsSuccess);
        Assert.Contains("open shift", result.Error);
        await using var verify = new GHOSTDbContext(options);
        Assert.Empty(await verify.Set<DebtPayment>().ToListAsync());
    }

    /// <summary>One person, and when <paramref name="owes"/> is given, one invoice that still owes that much.</summary>
    private static async Task<Guid> AddPerson(GHOSTDbContext db, Shift shift, Product product, string name, decimal? owes)
    {
        var customer = Customer.Create(name, null, Admin);
        await db.Customers.AddAsync(customer);
        if (owes is { } debt)
        {
            var sale = Sale.CheckoutCash(shift, Cashier, "GS-" + Guid.NewGuid().ToString("N")[..10],
                new[] { new Sale.ProductLine(product, 1m) }, null, null, "k-" + Guid.NewGuid().ToString("N")[..10],
                amountReceived: 100m - debt, debtCustomerName: name, customerId: customer.Id, allowDebt: true);
            await db.Sales.AddAsync(sale);
        }
        await db.SaveChangesAsync();
        return customer.Id;
    }

    /// <summary>A drawer with one product priced at 100 and enough stock to invoice a crowd of people once each.</summary>
    private static async Task<(Shift Shift, Product Product)> Crowd(GHOSTDbContext db, decimal stock = 400m)
    {
        var day = new BusinessDay(new DateOnly(2026, 12, 7));
        var shift = day.OpenShift(Cashier, 500m);
        await db.BusinessDays.AddAsync(day);
        var product = Product.CreateActive("كولا", null, null, "مشروبات", "علبة", 100m, Admin);
        product.ApplyMovement(StockMovementType.Purchase, stock, Admin, "رصيد", unitCost: 1m);
        await db.Products.AddAsync(product);
        await db.SaveChangesAsync();
        return (shift, product);
    }

    [Fact]
    public async Task A_partial_name_still_finds_the_people_who_owe()
    {
        var options = NewDatabase();
        await using var db = new GHOSTDbContext(options);
        var (shift, product) = await Crowd(db);
        await AddPerson(db, shift, product, "رضا أحمد", 30m);
        await AddPerson(db, shift, product, "رضوى", 20m);
        await AddPerson(db, shift, product, "سلمى", 10m);

        // A cashier may know only the first letters of a name. A partial name is a real question; the answer to it is a list of
        // names, and the balance is only ever read for the person he then picks (owner, 20 Dec 2026).
        var list = await Handler(db).ListAsync("رض");

        Assert.Equal(new[] { "رضا أحمد", "رضوى" }, list.Items.Select(d => d.CustomerName).OrderBy(n => n, StringComparer.Ordinal).ToArray());
        Assert.All(list.Items, d => Assert.True(d.Remaining > 0));
    }

    [Fact]
    public async Task The_balance_is_the_whole_open_debt_over_every_invoice()
    {
        var options = NewDatabase();
        await using var db = new GHOSTDbContext(options);
        var (customerId, _) = await Setup(db);

        // 60 left on the older invoice and 40 on the newer: one person, one figure, the whole of what he still owes.
        var row = Assert.Single((await Handler(db).ListAsync("رضا")).Items);
        Assert.Equal(customerId, row.CustomerId);
        Assert.Equal(100m, row.Remaining);
    }

    [Fact]
    public async Task Settled_people_never_take_the_cap_slots_from_a_debtor()
    {
        var options = NewDatabase();
        await using var db = new GHOSTDbContext(options);
        var (shift, product) = await Crowd(db);

        // Fifty-one people called by the same name who owe nothing, all of them sorting before the one who does.
        for (var i = 0; i < 51; i++)
            await AddPerson(db, shift, product, $"ديون أ{i:00}", owes: null);
        var debtor = await AddPerson(db, shift, product, "ديون ي", 60m);

        var list = await Handler(db).ListAsync("ديون");

        // The cap counts the people who owe, not everyone whose name matches, so a debtor cannot be pushed out by people who
        // have paid in full.
        var row = Assert.Single(list.Items);
        Assert.Equal(debtor, row.CustomerId);
        Assert.Equal(60m, row.Remaining);
    }

    [Fact]
    public async Task A_search_that_is_no_name_answers_nothing()
    {
        var options = NewDatabase();
        await using var db = new GHOSTDbContext(options);
        var (shift, product) = await Crowd(db);
        await AddPerson(db, shift, product, "رضا", 60m);

        // Tatweel and diacritics fold away to nothing, and the query's wildcards are not part of anybody's name: neither is a
        // name, and neither may answer with the people who owe.
        var store = new StaffDebtStore(db);
        foreach (var nothing in new[] { "\u0640\u0640\u0640", "\u064B\u064C", "%", "_", "%_" })
            Assert.Empty(await store.ListOpenAsync(nothing));
    }

    [Fact]
    public async Task Replaying_the_same_key_answers_the_debt_as_it_is_and_takes_no_second_payment()
    {
        var options = NewDatabase();
        await using var db = new GHOSTDbContext(options);
        var (customerId, _) = await Setup(db);
        var handler = Handler(db);

        var first = await handler.RecordPaymentAsync(new RecordStaffDebtPaymentCommand(customerId, 40m, Cashier, null, "same"));
        Assert.True(first.IsSuccess, first.Error);
        Assert.Equal(60m, first.Value!.Remaining);

        var replay = await handler.RecordPaymentAsync(new RecordStaffDebtPaymentCommand(customerId, 40m, Cashier, null, "same"));

        Assert.True(replay.IsSuccess, replay.Error);
        Assert.Equal(60m, replay.Value!.Remaining);
        await using var verify = new GHOSTDbContext(options);
        Assert.Equal(40m, (await verify.Set<DebtPayment>().ToListAsync()).Sum(p => p.Amount));
        Assert.Equal(640m, (await verify.Shifts.SingleAsync()).ExpectedCash);
    }
}
