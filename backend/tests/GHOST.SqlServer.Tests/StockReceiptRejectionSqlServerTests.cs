using GHOST.Application.Cash;
using GHOST.Application.Inventory;
using GHOST.Application.Suppliers;
using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Infrastructure.Persistence;
using GHOST.Infrastructure.Persistence.Repositories;
using Microsoft.EntityFrameworkCore;

namespace GHOST.SqlServer.Tests;

/// <summary>
/// QA-AX03 on a real SQL Server. Owner's ruling of 20 Dec 2026: a receipt is never rejected while a live supplier
/// payment is still linked to it (net of the payment and its reversal rows is not zero), for every payment term. The
/// original payment row is never changed; the only way to unblock a rejection is to reverse the payment through the
/// existing reversal path, which writes a new row linked to it. Nothing historical is modified, deleted or reversed.
///
/// The money and the lock are not provable in memory: every test here runs against a throwaway SQL Server database
/// (ScratchDb), through the same handlers the API uses.
/// </summary>
public sealed class StockReceiptRejectionSqlServerTests : IAsyncLifetime
{
    public Task InitializeAsync() => ScratchDb.EnterAsync();
    public Task DisposeAsync() => ScratchDb.LeaveAsync();

    // ---- T1 ------------------------------------------------------------------------------------------------------
    /// <summary>
    /// T1. A 300 credit receipt with a 300 payment on it, then a rejection: refused. The receipt stays approved, the
    /// stock is not taken back, no cash moves, no payment row is added, and the supplier's balance stays 0 rather than
    /// dropping to -300 (the defect: the rejection removed the purchase side and left the payment side behind).
    /// </summary>
    [ScratchFact]
    public async Task Rejecting_a_credit_receipt_with_a_live_payment_is_refused()
    {
        var (admin, staff, shiftId) = await ScratchDb.SeedOpenShiftAsync(1000m);
        var productId = await ScratchDb.SeedProductAsync(admin, 10m, stock: 0);
        var supplier = NewSupplier("T1");
        var receiptId = await ReceiveAsync(shiftId, staff, productId, supplier, 30m, 10m);
        await PayAsync(admin, supplier, 300m, receiptId);

        Assert.Equal(0m, await BalanceAsync(supplier));       // 300 owed on credit, 300 paid
        Assert.Equal(30m, await StockAsync(productId));
        var paymentsBefore = await PaymentRowCountAsync();

        await using var db = ScratchDb.NewContext();
        var rejected = await ReceiptHandlerFor(db).RejectAsync(
            new RejectReceiptCommand(receiptId, admin, "بضاعة غلط", ReceiptRejectionOutcome.ReverseCash, shiftId));

        Assert.False(rejected.IsSuccess, "a receipt carrying a live payment must not be rejected");
        Assert.Contains("live supplier payment", rejected.Error);

        await using var check = ScratchDb.NewContext();
        var receipt = await check.StockReceipts.AsNoTracking().SingleAsync(r => r.Id == receiptId);
        Assert.Equal(StockReceiptStatus.Approved, receipt.Status);
        Assert.Equal(30m, await StockAsync(productId));
        Assert.Equal(paymentsBefore, await PaymentRowCountAsync());
        Assert.Equal(0m, await BalanceAsync(supplier));
        Assert.Equal(1000m, await DrawerAsync(shiftId));
        Assert.DoesNotContain(await CashRowsAsync(shiftId), c => c.Direction == CashDirection.In && c.Amount == 300m);
    }

    // ---- T2 ------------------------------------------------------------------------------------------------------
    /// <summary>T2. The same credit receipt with no payment is still rejectable: the rule does not close rejection itself.</summary>
    [ScratchFact]
    public async Task A_credit_receipt_with_no_payment_is_still_rejectable()
    {
        var (admin, staff, shiftId) = await ScratchDb.SeedOpenShiftAsync(1000m);
        var productId = await ScratchDb.SeedProductAsync(admin, 10m, stock: 0);
        var supplier = NewSupplier("T2");
        var receiptId = await ReceiveAsync(shiftId, staff, productId, supplier, 30m, 10m);

        await using var db = ScratchDb.NewContext();
        var rejected = await ReceiptHandlerFor(db).RejectAsync(
            new RejectReceiptCommand(receiptId, admin, "بضاعة غلط", ReceiptRejectionOutcome.ReverseCash, shiftId));
        Assert.True(rejected.IsSuccess, rejected.Error);

        await using var check = ScratchDb.NewContext();
        Assert.Equal(StockReceiptStatus.Rejected,
            (await check.StockReceipts.AsNoTracking().SingleAsync(r => r.Id == receiptId)).Status);
    }

    // ---- T3أ -----------------------------------------------------------------------------------------------------
    /// <summary>
    /// T3أ. Fully reversed (net zero) unblocks the rejection. The payment row and its reversal row are both still there,
    /// untouched, before and after; the net is zero on both sides of the rejection.
    /// </summary>
    [ScratchFact]
    public async Task After_the_payment_is_fully_reversed_the_receipt_can_be_rejected()
    {
        var (admin, staff, shiftId) = await ScratchDb.SeedOpenShiftAsync(1000m);
        var productId = await ScratchDb.SeedProductAsync(admin, 10m, stock: 0);
        var supplier = NewSupplier("T3a");
        var receiptId = await ReceiveAsync(shiftId, staff, productId, supplier, 30m, 10m);
        var paymentId = await PayAsync(admin, supplier, 300m, receiptId);

        await using (var db = ScratchDb.NewContext())
        {
            var reversed = await PaymentsHandlerFor(db).ReverseAsync(new ReverseSupplierPaymentCommand(admin, paymentId, "المورد رجّع الفلوس"));
            Assert.True(reversed.IsSuccess, reversed.Error);
        }

        Assert.Equal(0m, await NetOnReceiptAsync(receiptId));
        Assert.Equal(2, await PaymentRowCountForReceiptAsync(receiptId));

        await using (var db = ScratchDb.NewContext())
        {
            var rejected = await ReceiptHandlerFor(db).RejectAsync(
                new RejectReceiptCommand(receiptId, admin, "بضاعة غلط", ReceiptRejectionOutcome.ReverseCash, shiftId));
            Assert.True(rejected.IsSuccess, rejected.Error);
        }

        await using var check = ScratchDb.NewContext();
        Assert.Equal(StockReceiptStatus.Rejected,
            (await check.StockReceipts.AsNoTracking().SingleAsync(r => r.Id == receiptId)).Status);
        // The original payment and its reversal are both still there, and the net is still zero: the rejection touched neither.
        Assert.Equal(2, await PaymentRowCountForReceiptAsync(receiptId));
        Assert.Equal(0m, await NetOnReceiptAsync(receiptId));
    }

    // ---- T3ب -----------------------------------------------------------------------------------------------------
    /// <summary>
    /// T3ب. A partial reversal (300 paid, 100 reversed, 200 still live) still blocks the rejection. The reversal row is
    /// planted directly because the screen's reversal path always reverses the whole payment; what is under test here is
    /// the net rule, not partial reversal support. Nothing new is written and the balance stays where it was.
    /// </summary>
    [ScratchFact]
    public async Task A_partially_reversed_payment_still_blocks_the_rejection()
    {
        var (admin, staff, shiftId) = await ScratchDb.SeedOpenShiftAsync(1000m);
        var productId = await ScratchDb.SeedProductAsync(admin, 10m, stock: 0);
        var supplier = NewSupplier("T3b");
        var receiptId = await ReceiveAsync(shiftId, staff, productId, supplier, 30m, 10m);
        var paymentId = await PayAsync(admin, supplier, 300m, receiptId);
        await PlantPaymentRowAsync(supplier, 100m, receiptId, admin, reversalOf: paymentId);

        Assert.Equal(200m, await NetOnReceiptAsync(receiptId));
        Assert.Equal(100m, await BalanceAsync(supplier));   // 300 still owed on the approved receipt, 200 of it already paid
        var paymentsBefore = await PaymentRowCountAsync();

        await using var db = ScratchDb.NewContext();
        var rejected = await ReceiptHandlerFor(db).RejectAsync(
            new RejectReceiptCommand(receiptId, admin, "بضاعة غلط", ReceiptRejectionOutcome.ReverseCash, shiftId));

        Assert.False(rejected.IsSuccess, "a partially reversed payment still leaves a live amount");
        Assert.Contains("live supplier payment", rejected.Error);

        await using var check = ScratchDb.NewContext();
        Assert.Equal(StockReceiptStatus.Approved,
            (await check.StockReceipts.AsNoTracking().SingleAsync(r => r.Id == receiptId)).Status);
        Assert.Equal(paymentsBefore, await PaymentRowCountAsync());
        Assert.Equal(200m, await NetOnReceiptAsync(receiptId));
        Assert.Equal(100m, await BalanceAsync(supplier));
        Assert.Equal(30m, await StockAsync(productId));
    }

    // ---- T4 ------------------------------------------------------------------------------------------------------
    /// <summary>
    /// T4. The check is on the receipt, not on the supplier's name: a payment that settles a different receipt of the
    /// same supplier does not block this rejection.
    /// </summary>
    [ScratchFact]
    public async Task A_payment_on_another_receipt_of_the_same_supplier_does_not_block_the_rejection()
    {
        var (admin, staff, shiftId) = await ScratchDb.SeedOpenShiftAsync(1000m);
        var firstProduct = await ScratchDb.SeedProductAsync(admin, 10m, stock: 0);
        var secondProduct = await ScratchDb.SeedProductAsync(admin, 10m, stock: 0);
        var supplier = NewSupplier("T4");
        var firstReceipt = await ReceiveAsync(shiftId, staff, firstProduct, supplier, 30m, 10m);   // 300
        var secondReceipt = await ReceiveAsync(shiftId, staff, secondProduct, supplier, 20m, 10m); // 200
        await PayAsync(admin, supplier, 200m, secondReceipt);

        Assert.Equal(300m, await BalanceAsync(supplier));   // 500 owed, 200 paid on the other receipt
        Assert.Equal(0m, await NetOnReceiptAsync(firstReceipt));

        await using var db = ScratchDb.NewContext();
        var rejected = await ReceiptHandlerFor(db).RejectAsync(
            new RejectReceiptCommand(firstReceipt, admin, "بضاعة غلط", ReceiptRejectionOutcome.ReverseCash, shiftId));
        Assert.True(rejected.IsSuccess, rejected.Error);

        await using var check = ScratchDb.NewContext();
        Assert.Equal(StockReceiptStatus.Rejected,
            (await check.StockReceipts.AsNoTracking().SingleAsync(r => r.Id == firstReceipt)).Status);
        Assert.Equal(StockReceiptStatus.Approved,
            (await check.StockReceipts.AsNoTracking().SingleAsync(r => r.Id == secondReceipt)).Status);
    }

    // ---- T5 ------------------------------------------------------------------------------------------------------
    /// <summary>
    /// T5. A historical case (rejected credit receipt carrying a live payment) is left exactly as it is: the rejection
    /// path refuses it because it is already decided, no row is written, nothing is auto-reversed, and the balance still
    /// reads -300. The historical rows are planted directly; the code under test only ever reads them.
    /// </summary>
    [ScratchFact]
    public async Task A_historical_rejected_receipt_with_a_payment_is_left_untouched()
    {
        var (admin, staff, shiftId) = await ScratchDb.SeedOpenShiftAsync(1000m);
        var productId = await ScratchDb.SeedProductAsync(admin, 10m, stock: 0);
        var supplier = NewSupplier("T5");
        var receiptId = await ReceiveAsync(shiftId, staff, productId, supplier, 30m, 10m);
        var paymentId = await PayAsync(admin, supplier, 300m, receiptId);
        // The historical shape QA-AX03 found: the rejection happened while the payment was live.
        await MarkRejectedDirectlyAsync(receiptId, admin, "بضاعة غلط");

        var paymentsBefore = await PaymentRowCountAsync();
        var cashBefore = (await CashRowsAsync(shiftId)).Count;
        var stockBefore = await StockAsync(productId);
        Assert.Equal(-300m, await BalanceAsync(supplier));

        await using (var db = ScratchDb.NewContext())
        {
            var rejected = await ReceiptHandlerFor(db).RejectAsync(
                new RejectReceiptCommand(receiptId, admin, "محاولة تانية", ReceiptRejectionOutcome.ReverseCash, shiftId));
            Assert.False(rejected.IsSuccess, "an already rejected receipt is never decided twice");
        }

        await using var check = ScratchDb.NewContext();
        var receipt = await check.StockReceipts.AsNoTracking().SingleAsync(r => r.Id == receiptId);
        Assert.Equal(StockReceiptStatus.Rejected, receipt.Status);
        Assert.Equal("بضاعة غلط", receipt.RejectionReason);
        Assert.Equal(paymentsBefore, await PaymentRowCountAsync());
        Assert.Equal(0, await check.SupplierPayments.CountAsync(p => p.ReversalOfId == paymentId));
        Assert.Equal(cashBefore, (await CashRowsAsync(shiftId)).Count);
        Assert.Equal(stockBefore, await StockAsync(productId));
        // No automatic correction of the historical balance: it still reads the wrong -300, waiting for the owner's case-by-case decision.
        Assert.Equal(-300m, await BalanceAsync(supplier));
    }

    // ---- T6 ------------------------------------------------------------------------------------------------------
    /// <summary>
    /// T6. A payment recorded at the same moment as the rejection: exactly one of them wins. Either the payment lands and
    /// the rejection is refused, or the rejection lands and the payment is refused for a rejected receipt. Both must never
    /// succeed, because that is exactly how the historical cases were made.
    /// </summary>
    [ScratchFact]
    public async Task Recording_a_payment_while_the_rejection_runs_leaves_one_outcome()
    {
        var (admin, staff, shiftId) = await ScratchDb.SeedOpenShiftAsync(1000m);
        var productId = await ScratchDb.SeedProductAsync(admin, 10m, stock: 0);
        var supplier = NewSupplier("T6");
        var receiptId = await ReceiveAsync(shiftId, staff, productId, supplier, 30m, 10m);

        await using var paymentDb = ScratchDb.NewContext();
        await using var rejectionDb = ScratchDb.NewContext();

        var payment = PaymentsHandlerFor(paymentDb).RecordAsync(new RecordSupplierPaymentCommand(
            admin, supplier, 300m, DateTimeOffset.UtcNow, MoneySource.Outside, null, receiptId, "ci: paid while rejecting", null));
        var rejection = ReceiptHandlerFor(rejectionDb).RejectAsync(
            new RejectReceiptCommand(receiptId, admin, "بضاعة غلط", ReceiptRejectionOutcome.ReverseCash, shiftId));

        await Task.WhenAll(payment, rejection);
        var paid = await payment;
        var rejected = await rejection;

        Assert.NotEqual(paid.IsSuccess, rejected.IsSuccess);

        await using var check = ScratchDb.NewContext();
        var receipt = await check.StockReceipts.AsNoTracking().SingleAsync(r => r.Id == receiptId);
        if (rejected.IsSuccess)
        {
            Assert.Equal(StockReceiptStatus.Rejected, receipt.Status);
            Assert.Equal(0, await check.SupplierPayments.CountAsync(p => p.ReceiptId == receiptId));
        }
        else
        {
            Assert.Equal(StockReceiptStatus.Approved, receipt.Status);
            Assert.Equal(1, await check.SupplierPayments.CountAsync(p => p.ReceiptId == receiptId && p.ReversalOfId == null));
        }
    }

    // ---- T7 ------------------------------------------------------------------------------------------------------
    /// <summary>
    /// T7. The block covers every payment term, not only credit. For a cash purchase the balance was never wrong (a
    /// payment on a non-credit receipt is not counted in it), which is the point: the block here is the owner's rule, not
    /// a reaction to a negative balance. Every term is refused the same way: no status change, no stock back, no cash
    /// movement, no payment row.
    /// </summary>
    [ScratchTheory]
    [InlineData(StockReceiptPaymentTerms.PaidInCash)]
    [InlineData(StockReceiptPaymentTerms.OnCredit)]
    [InlineData(StockReceiptPaymentTerms.Opening)]
    [InlineData(StockReceiptPaymentTerms.PaidFromTreasury)]
    public async Task A_receipt_with_a_live_payment_is_refused_for_every_payment_term(StockReceiptPaymentTerms terms)
    {
        var (admin, staff, shiftId) = await ScratchDb.SeedOpenShiftAsync(1000m);
        var productId = await ScratchDb.SeedProductAsync(admin, 10m, stock: 0);
        var supplier = NewSupplier("T7-" + terms);
        var receiptId = await ReceiveAsync(shiftId, staff, productId, supplier, 30m, 10m, terms);
        // Planted directly: the payment screen refuses a payment on a receipt that is not on credit, and the point of
        // this case is the rejection rule, not how the payment got there.
        await PlantPaymentRowAsync(supplier, 300m, receiptId, admin);

        var balanceBefore = await BalanceAsync(supplier);
        var drawerBefore = await DrawerAsync(shiftId);
        var paymentsBefore = await PaymentRowCountAsync();

        await using var db = ScratchDb.NewContext();
        var rejected = await ReceiptHandlerFor(db).RejectAsync(
            new RejectReceiptCommand(receiptId, admin, "بضاعة غلط", ReceiptRejectionOutcome.ReverseCash, shiftId));

        Assert.False(rejected.IsSuccess, $"{terms}: a receipt carrying a live payment must not be rejected");
        Assert.Contains("live supplier payment", rejected.Error);

        await using var check = ScratchDb.NewContext();
        Assert.Equal(StockReceiptStatus.Approved,
            (await check.StockReceipts.AsNoTracking().SingleAsync(r => r.Id == receiptId)).Status);
        Assert.Equal(30m, await StockAsync(productId));
        Assert.Equal(balanceBefore, await BalanceAsync(supplier));
        Assert.Equal(drawerBefore, await DrawerAsync(shiftId));
        Assert.Equal(paymentsBefore, await PaymentRowCountAsync());
        Assert.DoesNotContain(await CashRowsAsync(shiftId), c => c.Direction == CashDirection.In && c.Amount == 300m);
        Assert.Equal(0, await check.Set<TreasuryCashIn>().CountAsync(c => c.SourceId == receiptId));
    }

    // ---- T8 ------------------------------------------------------------------------------------------------------
    /// <summary>
    /// T8. The rejection that is still allowed writes what it always wrote: the stock comes back and no cash moves for a
    /// credit purchase. The balance is untouched because nothing on the payment side changed.
    /// </summary>
    [ScratchFact]
    public async Task Rejecting_a_credit_receipt_without_a_payment_writes_no_cash()
    {
        var (admin, staff, shiftId) = await ScratchDb.SeedOpenShiftAsync(1000m);
        var productId = await ScratchDb.SeedProductAsync(admin, 10m, stock: 0);
        var supplier = NewSupplier("T8");
        var receiptId = await ReceiveAsync(shiftId, staff, productId, supplier, 30m, 10m);

        var cashBefore = (await CashRowsAsync(shiftId)).Count;
        Assert.Equal(300m, await BalanceAsync(supplier));

        await using (var db = ScratchDb.NewContext())
        {
            var rejected = await ReceiptHandlerFor(db).RejectAsync(
                new RejectReceiptCommand(receiptId, admin, "بضاعة غلط", ReceiptRejectionOutcome.ReverseCash, shiftId));
            Assert.True(rejected.IsSuccess, rejected.Error);
        }

        await using var check = ScratchDb.NewContext();
        Assert.Equal(StockReceiptStatus.Rejected,
            (await check.StockReceipts.AsNoTracking().SingleAsync(r => r.Id == receiptId)).Status);
        Assert.Equal(0m, await StockAsync(productId));
        Assert.Equal(cashBefore, (await CashRowsAsync(shiftId)).Count);
        Assert.Equal(1000m, await DrawerAsync(shiftId));
        // The purchase side left with the rejection and nothing was ever paid on it: the balance is zero, not 300.
        Assert.Equal(0m, await BalanceAsync(supplier));
        Assert.Equal(0, await check.SupplierPayments.CountAsync(p => p.ReceiptId == receiptId));
    }

    // ---- handlers and seeds ---------------------------------------------------------------------------------------

    private static string NewSupplier(string tag) => $"مورد-{tag}-" + Guid.NewGuid().ToString("N")[..8];

    /// <summary>The receipt handler as the API wires it: a real write transaction behind it.</summary>
    private static StockReceiptHandler ReceiptHandlerFor(GHOSTDbContext db) =>
        new(new StockReceiptRepository(db), new ProductRepository(db), new ShiftRepository(db), new UnitOfWork(db),
            new AuditTrail(db), StockGates.For(db), new SqlWriteTransaction(db), treasury: TreasuryFor(db));

    /// <summary>The payment handler as the API wires it: a real write transaction behind it, so the receipt lock is real.</summary>
    private static SupplierPaymentsHandler PaymentsHandlerFor(GHOSTDbContext db) =>
        new(new MoneyLedgerRepository(db), new ShiftRepository(db), new UnitOfWork(db), new AuditTrail(db),
            TreasuryFor(db), new TreasuryRepository(db), new SqlWriteTransaction(db));

    private static TreasuryHandler TreasuryFor(GHOSTDbContext db) =>
        new(new ShiftRepository(db), new TreasuryRepository(db), new UnitOfWork(db), new AuditTrail(db), new SqlWriteTransaction(db));

    /// <summary>A receipt recorded the way the venue records one: stock up, and cash out of the drawer only for a cash purchase.</summary>
    private static async Task<Guid> ReceiveAsync(
        Guid shiftId, Guid staff, Guid productId, string supplier, decimal quantity, decimal unitCost,
        StockReceiptPaymentTerms terms = StockReceiptPaymentTerms.OnCredit)
    {
        await using var db = ScratchDb.NewContext();
        var shift = await new ShiftRepository(db).GetWithCashAsync(shiftId);
        var product = await db.Products.SingleAsync(p => p.Id == productId);
        var receipt = StockReceipt.Receive(shift!, staff, supplier,
            new[] { new StockReceipt.Line(product, quantity, unitCost, null) },
            invoiceReference: "ci-ax03", paymentTerms: terms);
        db.StockReceipts.Add(receipt);
        await db.SaveChangesAsync();
        return receipt.Id;
    }

    /// <summary>A real payment through the payment handler, so the row and its money side are the production ones.</summary>
    private static async Task<Guid> PayAsync(Guid admin, string supplier, decimal amount, Guid receiptId)
    {
        await using var db = ScratchDb.NewContext();
        var paid = await PaymentsHandlerFor(db).RecordAsync(new RecordSupplierPaymentCommand(
            admin, supplier, amount, DateTimeOffset.UtcNow, MoneySource.Outside, null, receiptId, "ci: ax03", null));
        Assert.True(paid.IsSuccess, paid.Error);
        return paid.Value!.PaymentId;
    }

    /// <summary>
    /// A payment row written straight into the table: used where the screen would refuse to create one (a receipt that is
    /// not on credit) and for a partial reversal, which the reversal path never writes by itself.
    /// </summary>
    private static async Task PlantPaymentRowAsync(string supplier, decimal amount, Guid receiptId, Guid createdBy, Guid? reversalOf = null)
    {
        await using var db = ScratchDb.NewContext();
        const string head =
            "INSERT INTO dbo.SupplierPayments ([Id],[SupplierName],[Amount],[PaidAt],[Source],[ShiftId],[ReceiptId],[Note],[CreatedById],[ReversalOfId],[IdempotencyKey],[CreatedAt],[UpdatedAt]) VALUES ";
        if (reversalOf is { } original)
            await db.Database.ExecuteSqlRawAsync(
                head + "({0},{1},{2},SYSDATETIMEOFFSET(),{3},NULL,{4},NULL,{5},{6},NULL,SYSDATETIMEOFFSET(),NULL)",
                Guid.NewGuid(), supplier, amount, (int)MoneySource.Outside, receiptId, createdBy, original);
        else
            await db.Database.ExecuteSqlRawAsync(
                head + "({0},{1},{2},SYSDATETIMEOFFSET(),{3},NULL,{4},NULL,{5},NULL,NULL,SYSDATETIMEOFFSET(),NULL)",
                Guid.NewGuid(), supplier, amount, (int)MoneySource.Outside, receiptId, createdBy);
    }

    /// <summary>The historical shape: a receipt already rejected while a live payment sat on it. Written directly, never through the rule.</summary>
    private static async Task MarkRejectedDirectlyAsync(Guid receiptId, Guid admin, string reason)
    {
        await using var db = ScratchDb.NewContext();
        await db.Database.ExecuteSqlRawAsync(
            "UPDATE dbo.StockReceipts SET [Status] = {0}, [DecidedById] = {1}, [DecidedAt] = SYSDATETIMEOFFSET(), " +
            "[RejectionReason] = {2}, [RejectionOutcome] = {3}, [UpdatedAt] = SYSDATETIMEOFFSET() WHERE [Id] = {4}",
            (int)StockReceiptStatus.Rejected, admin, reason, (int)ReceiptRejectionOutcome.ReverseCash, receiptId);
    }

    private static async Task<decimal> BalanceAsync(string supplier)
    {
        await using var db = ScratchDb.NewContext();
        return await new MoneyLedgerRepository(db).SupplierBalanceAsync(supplier);
    }

    private static async Task<decimal> NetOnReceiptAsync(Guid receiptId)
    {
        await using var db = ScratchDb.NewContext();
        return decimal.Round(await db.SupplierPayments.AsNoTracking()
            .Where(p => p.ReceiptId == receiptId)
            .SumAsync(p => (decimal?)(p.ReversalOfId == null ? p.Amount : -p.Amount)) ?? 0m, 2, MidpointRounding.AwayFromZero);
    }

    private static async Task<int> PaymentRowCountAsync()
    {
        await using var db = ScratchDb.NewContext();
        return await db.SupplierPayments.CountAsync();
    }

    private static async Task<int> PaymentRowCountForReceiptAsync(Guid receiptId)
    {
        await using var db = ScratchDb.NewContext();
        return await db.SupplierPayments.CountAsync(p => p.ReceiptId == receiptId);
    }

    private static async Task<decimal> StockAsync(Guid productId)
    {
        await using var db = ScratchDb.NewContext();
        return (await db.Products.AsNoTracking().SingleAsync(p => p.Id == productId)).StockQuantity;
    }

    private static async Task<decimal> DrawerAsync(Guid shiftId)
    {
        await using var db = ScratchDb.NewContext();
        return (await new ShiftRepository(db).GetWithCashAsync(shiftId))!.ExpectedCash;
    }

    private static async Task<IReadOnlyList<CashTransaction>> CashRowsAsync(Guid shiftId)
    {
        await using var db = ScratchDb.NewContext();
        return (await new ShiftRepository(db).GetWithCashAsync(shiftId))!.CashTransactions.ToList();
    }
}
