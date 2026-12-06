using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Infrastructure.Persistence;
using GHOST.Infrastructure.Persistence.Repositories;
using Microsoft.EntityFrameworkCore;

namespace GHOST.Tests.Suppliers;

/// <summary>
/// The supplier balance is what the shop still owes on credit. A receipt paid in cash left the drawer when it was
/// received, so money paid later against that receipt settles nothing: counting it as a repayment took it off a debt
/// that was never recorded and pushed the balance below zero.
/// </summary>
public sealed class SupplierBalanceTests
{
    private static readonly Guid Staff = Guid.NewGuid();
    private static readonly Guid Admin = Guid.NewGuid();
    private const string Supplier = "مصطفى حسنين";

    private static GHOSTDbContext NewDb()
        => new(new DbContextOptionsBuilder<GHOSTDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString("N")).Options);

    private static StockReceipt Receipt(GHOSTDbContext db, decimal unitCost, StockReceiptPaymentTerms terms)
    {
        var shift = new BusinessDay(new DateOnly(2026, 12, 3)).OpenShift(Staff, 5000m);
        db.Shifts.Add(shift);
        var cola = Product.CreateActive("كولا", null, null, "مشروبات", "علبة", 20m, Admin);
        db.Products.Add(cola);
        var receipt = StockReceipt.Receive(shift, Staff, Supplier,
            new[] { new StockReceipt.Line(cola, 1, unitCost, null) }, paymentTerms: terms);
        db.StockReceipts.Add(receipt);
        db.SaveChanges();
        return receipt;
    }

    [Fact]
    public async Task A_payment_against_a_cash_receipt_is_not_a_repayment()
    {
        await using var db = NewDb();
        var receipt = Receipt(db, 500m, StockReceiptPaymentTerms.PaidInCash);
        db.SupplierPayments.Add(SupplierPayment.Record(Supplier, 100m, DateTimeOffset.UtcNow, MoneySource.Outside, Admin, receiptId: receipt.Id));
        await db.SaveChangesAsync();

        var ledger = new MoneyLedgerRepository(db);

        Assert.Equal(0m, await ledger.SupplierBalanceAsync(Supplier));
    }

    [Fact]
    public async Task A_payment_against_a_credit_receipt_still_settles_it()
    {
        await using var db = NewDb();
        var receipt = Receipt(db, 1000m, StockReceiptPaymentTerms.OnCredit);
        db.SupplierPayments.Add(SupplierPayment.Record(Supplier, 400m, DateTimeOffset.UtcNow, MoneySource.Outside, Admin, receiptId: receipt.Id));
        await db.SaveChangesAsync();

        var ledger = new MoneyLedgerRepository(db);

        Assert.Equal(600m, await ledger.SupplierBalanceAsync(Supplier));
    }

    [Fact]
    public async Task A_payment_on_account_still_settles_the_credit_balance()
    {
        await using var db = NewDb();
        Receipt(db, 1000m, StockReceiptPaymentTerms.OnCredit);
        db.SupplierPayments.Add(SupplierPayment.Record(Supplier, 250m, DateTimeOffset.UtcNow, MoneySource.Outside, Admin));
        await db.SaveChangesAsync();

        var ledger = new MoneyLedgerRepository(db);

        Assert.Equal(750m, await ledger.SupplierBalanceAsync(Supplier));
    }

    [Fact]
    public async Task The_supplier_balances_page_uses_the_same_rule()
    {
        await using var db = NewDb();
        var cash = Receipt(db, 500m, StockReceiptPaymentTerms.PaidInCash);
        var credit = Receipt(db, 1000m, StockReceiptPaymentTerms.OnCredit);
        db.SupplierPayments.Add(SupplierPayment.Record(Supplier, 100m, DateTimeOffset.UtcNow, MoneySource.Outside, Admin, receiptId: cash.Id));
        db.SupplierPayments.Add(SupplierPayment.Record(Supplier, 400m, DateTimeOffset.UtcNow, MoneySource.Outside, Admin, receiptId: credit.Id));
        await db.SaveChangesAsync();

        var page = await new SupplierQueries(db).GetBalancesAsync();

        var row = Assert.Single(page.Items);
        Assert.Equal(600m, row.Balance);
        Assert.Equal(400m, row.Paid);
    }
}
