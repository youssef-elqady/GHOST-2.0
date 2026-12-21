using GHOST.Application.Abstractions.Auditing;
using GHOST.Application.Abstractions.Persistence;
using GHOST.Application.Cash;
using GHOST.Application.Inventory;
using GHOST.Domain.Entities;
using GHOST.Domain.Enums;

namespace GHOST.Tests.Inventory;

/// <summary>
/// Paying a stock invoice from the venue's treasury (owner, 13 Dec 2026: "الادمن يقدر يزود ويكتب بردو فاتورة سعرها ولو دفع
/// من الخزينة او الدرج ولا أجل لحساب مورد"). Three ways to settle one receipt: the shift's drawer, the safe, or the
/// supplier's account. The safe is not a drawer: it is the same pool the expense and supplier-payment screens settle
/// from, guarded by what it really holds, and it is the owner's money, so only an Admin may spend it.
/// </summary>
public sealed class StockReceiptTreasuryTests
{
    private static readonly Guid Staff = Guid.NewGuid();
    private static readonly Guid Admin = Guid.NewGuid();

    private sealed class FakeReceipts : IStockReceiptRepository
    {
        public List<StockReceipt> Saved { get; } = new();
        public List<StockReceipt> Pending { get; } = new();
        public Task<StockReceipt?> GetAsync(Guid id, CancellationToken ct = default) => Task.FromResult(Saved.FirstOrDefault(r => r.Id == id));
        public Task<IReadOnlyList<StockReceipt>> ListAsync(StockReceiptStatus? status, Guid? createdById, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<StockReceipt>>(Saved.ToList());
        public Task<StockReceipt?> GetByIdempotencyKeyAsync(Guid createdById, string key, CancellationToken ct = default)
            => Task.FromResult(Saved.FirstOrDefault(r => r.CreatedById == createdById && r.IdempotencyKey == key));
        public Task AddAsync(StockReceipt receipt, CancellationToken ct = default) { Pending.Add(receipt); return Task.CompletedTask; }
        // These fakes hold receipts only: no supplier payment is ever linked to them, so the live net is always zero.
        public Task<decimal> NetLivePaymentsOnReceiptAsync(Guid receiptId, CancellationToken ct = default) => Task.FromResult(0m);
    }

    private sealed class FakeUnitOfWork(FakeReceipts receipts) : IUnitOfWork
    {
        public Task<int> SaveChangesAsync(CancellationToken ct = default)
        {
            receipts.Saved.AddRange(receipts.Pending);
            receipts.Pending.Clear();
            return Task.FromResult(1);
        }
    }

    private sealed class FakeShifts(params Shift[] shifts) : IShiftRepository
    {
        public Task<Shift?> GetWithCashAsync(Guid id, CancellationToken ct = default) => Task.FromResult(shifts.FirstOrDefault(s => s.Id == id));
        public Task<Shift?> GetAsync(Guid id, CancellationToken ct = default) => Task.FromResult(shifts.FirstOrDefault(s => s.Id == id));
        public Task<IReadOnlyList<Shift>> GetOpenShiftsWithCashAsync(CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<Shift>>(shifts.Where(s => s.Status == ShiftStatus.Open).ToList());
        public Task<IReadOnlyList<Shift>> GetOpenShiftsForUserWithCashAsync(Guid staffId, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<Shift>>(shifts.Where(s => s.Status == ShiftStatus.Open && s.StaffUserId == staffId).ToList());
        public Task<bool> HandoverExistsAsync(Guid shiftId, Guid handoverToUserId, CancellationToken ct = default) => Task.FromResult(false);
        public Task AddHandoverAsync(ShiftHandover handover, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class FakeTreasury : ITreasuryRepository
    {
        public readonly List<TreasuryDraw> Added = new();
        public Task<ClosedShiftCashSnapshot?> GetLatestClosedShiftCashAsync(CancellationToken ct = default) => Task.FromResult<ClosedShiftCashSnapshot?>(null);
        public Task AddDrawAsync(TreasuryDraw draw, CancellationToken ct = default) { Added.Add(draw); return Task.CompletedTask; }
        public Task<TreasuryDraw?> FindDrawByIdempotencyKeyAsync(string key, CancellationToken ct = default)
            => Task.FromResult(Added.FirstOrDefault(d => d.IdempotencyKey == key));
        public Task<IReadOnlyList<TreasuryDraw>> ListDrawsAsync(CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<TreasuryDraw>>(Added);
        public Task<IReadOnlyList<TreasuryCashInBalance>> GetCashInBalancesAsync(CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<TreasuryCashInBalance>>(Array.Empty<TreasuryCashInBalance>());
        public List<TreasuryCashIn> CashIns { get; } = new();
        public Task AddCashInAsync(TreasuryCashIn cashIn, CancellationToken ct = default) { CashIns.Add(cashIn); return Task.CompletedTask; }
        public Task<TreasuryCashIn?> FindCashInByIdempotencyKeyAsync(string key, CancellationToken ct = default) => Task.FromResult<TreasuryCashIn?>(null);
        public Task<IReadOnlyList<TreasuryCashIn>> ListCashInsAsync(CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<TreasuryCashIn>>(Array.Empty<TreasuryCashIn>());
    }

    private sealed class FakeProducts(params Product[] products) : IProductRepository
    {
        public Task<Product?> GetAsync(Guid id, CancellationToken ct = default) => Task.FromResult(products.FirstOrDefault(p => p.Id == id));
        public Task<Product?> GetByBarcodeAsync(string b, CancellationToken ct = default) => Task.FromResult<Product?>(null);
        public Task<bool> BarcodeExistsAsync(string b, CancellationToken ct = default) => Task.FromResult(false);
        public Task<IReadOnlyList<Product>> ListAsync(ProductStatus? s, string? q, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<Product>>(products);
        public Task<IReadOnlyList<StockMovement>> GetMovementsAsync(Guid id, int take, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<StockMovement>>(Array.Empty<StockMovement>());
        public Task<IReadOnlyList<Product>> GetManyAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<Product>>(products.Where(p => ids.Contains(p.Id)).ToList());
        public Task<IReadOnlyDictionary<Guid, decimal>> GetCorrectedQuantitiesAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyDictionary<Guid, decimal>>(new Dictionary<Guid, decimal>());
        public Task AddAsync(Product p, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class NoAudit : IAuditTrail
    {
        public void Record(Guid actorUserId, string action, string entityType, string entityId, string? newValuesJson = null) { }
    }

    private static Product Cola() => Product.CreateActive("Cola", null, null, "Drinks", "can", 20m, Admin);

    private static Shift OpenShift(decimal opening)
        => new BusinessDay(new DateOnly(2026, 12, 13)).OpenShift(Staff, opening);

    private static (StockReceiptHandler Handler, FakeReceipts Receipts, FakeTreasury Draws) Build(Shift shift, Product cola)
    {
        var receipts = new FakeReceipts();
        var shifts = new FakeShifts(shift);
        var draws = new FakeTreasury();
        var treasury = new TreasuryHandler(shifts, draws, new FakeUnitOfWork(receipts), new NoAudit());
        var handler = new StockReceiptHandler(receipts, new FakeProducts(cola), shifts, new FakeUnitOfWork(receipts), new NoAudit(), StockGates.Open,
            treasury: treasury);
        return (handler, receipts, draws);
    }

    // ---- The receipt itself ---------------------------------------------------------------------------------------

    [Fact]
    public void ATreasuryReceipt_RaisesStock_AndTakesNothingFromTheDrawer()
    {
        var shift = OpenShift(500m);
        var cola = Cola();

        var receipt = StockReceipt.Receive(shift, Admin, "مصطفى", new[] { new StockReceipt.Line(cola, 10, 12m, null) },
            paymentTerms: StockReceiptPaymentTerms.PaidFromTreasury);

        Assert.Equal(StockReceiptPaymentTerms.PaidFromTreasury, receipt.PaymentTerms);
        Assert.Equal(120m, receipt.TotalCost);
        Assert.Equal(10m, cola.StockQuantity);
        // The money leaves the safe in the handler; the receipt writes no drawer movement of its own.
        Assert.Equal(500m, shift.ExpectedCash);
        Assert.DoesNotContain(shift.CashTransactions, c => c.Type == CashTransactionType.StockPurchase);
    }

    [Fact]
    public void CashAndTreasury_AreTheTwoModesThatPaidSomething_SoOnlyTheyGiveMoneyBack()
    {
        var shift = OpenShift(500m);
        var cola = Cola();

        var cash = StockReceipt.Receive(shift, Admin, null, new[] { new StockReceipt.Line(cola, 1, 10m, null) });
        var treasury = StockReceipt.Receive(shift, Admin, null, new[] { new StockReceipt.Line(cola, 1, 10m, null) },
            paymentTerms: StockReceiptPaymentTerms.PaidFromTreasury);
        var credit = StockReceipt.Receive(shift, Admin, "مصطفى", new[] { new StockReceipt.Line(cola, 1, 10m, null) },
            paymentTerms: StockReceiptPaymentTerms.OnCredit);
        var opening = StockReceipt.Receive(shift, Admin, null, new[] { new StockReceipt.Line(cola, 1, 10m, null) },
            paymentTerms: StockReceiptPaymentTerms.Opening);

        Assert.True(cash.PaidFromCash);
        Assert.True(treasury.PaidFromCash);
        Assert.False(credit.PaidFromCash);
        Assert.False(opening.PaidFromCash);
    }

    /// <summary>
    /// Owner, 13 Dec 2026: a rejected receipt is a reversal like any other, and a reversal returns the money to the source
    /// it left. The safe paid, so the safe gets it back and no drawer moves. This replaces the earlier expectation that the
    /// money went into whichever drawer was open, which left the safe short by the whole invoice.
    /// </summary>
    [Fact]
    public void RejectingATreasuryReceipt_NeverPutsTheMoneyIntoADrawer()
    {
        var payingShift = OpenShift(500m);
        var receivingShift = new BusinessDay(new DateOnly(2026, 12, 13)).OpenShift(Staff, 100m);
        var cola = Cola();
        var receipt = StockReceipt.Receive(payingShift, Admin, "مصطفى", new[] { new StockReceipt.Line(cola, 10, 12m, null) },
            paymentTerms: StockReceiptPaymentTerms.PaidFromTreasury);

        receipt.Reject(Admin, "الفاتورة غلط", ReceiptRejectionOutcome.ReverseCash,
            new Dictionary<Guid, Product> { [cola.Id] = cola }, receivingShift, 0m);

        Assert.Equal(StockReceiptStatus.Rejected, receipt.Status);
        Assert.Equal(0m, cola.StockQuantity);
        // No drawer takes treasury money: both drawers stand exactly where they stood.
        Assert.Equal(100m, receivingShift.ExpectedCash);
        Assert.Equal(500m, payingShift.ExpectedCash);
        Assert.DoesNotContain(receivingShift.CashTransactions, c => c.Type == CashTransactionType.StockPurchaseReversal);
    }

    /// <summary>
    /// The test the patch was missing: rejecting a treasury-paid receipt through the handler must leave the treasury whole,
    /// with the money back as its own movement named against the receipt, and the original settlement untouched.
    /// </summary>
    [Fact]
    public async Task RejectingATreasuryReceipt_PutsTheMoneyBackInTheTreasury_AndKeepsTheOriginalMovement()
    {
        var shift = OpenShift(500m);
        var cola = Cola();
        var (handler, receipts, draws) = Build(shift, cola);

        var made = await handler.CreateAsync(new CreateReceiptCommand(shift.Id, Admin, "مصطفى",
            new[] { new ReceiptLineInput(cola.Id, 10, 12m, null) }, PaymentTerms: StockReceiptPaymentTerms.PaidFromTreasury));
        Assert.True(made.IsSuccess, made.Error);
        var original = Assert.Single(draws.Added);
        var receiptId = Assert.Single(receipts.Saved).Id;

        var rejected = await handler.RejectAsync(new RejectReceiptCommand(receiptId, Admin, "الفاتورة غلط",
            ReceiptRejectionOutcome.ReverseCash, CashReturnShiftId: null));

        Assert.True(rejected.IsSuccess, rejected.Error);
        // The money is back in the safe, as a named reversal that points at the receipt.
        var back = Assert.Single(draws.CashIns);
        Assert.Equal(120m, back.Amount);
        Assert.Equal(TreasuryCashPurpose.StockPurchaseReversal, back.Purpose);
        Assert.Equal(nameof(StockReceipt), back.SourceType);
        Assert.Equal(receiptId, back.SourceId);
        // The original settlement is still there, unchanged: a reversal is a new movement, never an edit.
        Assert.Same(original, Assert.Single(draws.Added));
        Assert.Equal(120m, original.Amount);
        // And the stock is back where it started.
        Assert.Equal(0m, cola.StockQuantity);
    }

    // ---- The handler: the safe really pays -------------------------------------------------------------------------

    [Fact]
    public async Task AnAdminTreasuryReceipt_SettlesFromTheSafe_AndRecordsTheOutflow()
    {
        var shift = OpenShift(500m);
        var cola = Cola();
        var (handler, receipts, draws) = Build(shift, cola);

        var result = await handler.CreateAsync(new CreateReceiptCommand(shift.Id, Admin, "مصطفى",
            new[] { new ReceiptLineInput(cola.Id, 10, 12m, null) }, PaymentTerms: StockReceiptPaymentTerms.PaidFromTreasury));

        Assert.True(result.IsSuccess, result.Error);
        var saved = Assert.Single(receipts.Saved);
        Assert.Equal(StockReceiptPaymentTerms.PaidFromTreasury, saved.PaymentTerms);
        Assert.Equal(10m, cola.StockQuantity);
        // While a shift is open the safe rides that drawer, so the drawer really does hold 120 less.
        Assert.Equal(380m, shift.ExpectedCash);
        var draw = Assert.Single(draws.Added);
        Assert.Equal(120m, draw.Amount);
        var part = Assert.Single(draw.Parts);
        Assert.Equal(shift.Id, part.ShiftId);
        Assert.Equal(120m, part.Amount);
    }

    [Fact]
    public async Task ATreasuryReceipt_IsRefused_WhenTheSafeCannotCoverIt()
    {
        var shift = OpenShift(0m);
        var cola = Cola();
        var (handler, receipts, draws) = Build(shift, cola);

        var result = await handler.CreateAsync(new CreateReceiptCommand(shift.Id, Admin, "مصطفى",
            new[] { new ReceiptLineInput(cola.Id, 10, 12m, null) }, PaymentTerms: StockReceiptPaymentTerms.PaidFromTreasury));

        Assert.False(result.IsSuccess);
        Assert.Contains("treasury does not hold enough", result.Error);
        // Nothing is saved and no settlement is written, so the refusal leaves the books exactly as they were.
        Assert.Empty(receipts.Saved);
        Assert.Empty(draws.Added);
    }

    [Fact]
    public async Task ACashReceipt_StillComesOutOfTheDrawer_AndWritesNoSettlement()
    {
        var shift = OpenShift(500m);
        var cola = Cola();
        var (handler, receipts, draws) = Build(shift, cola);

        var result = await handler.CreateAsync(new CreateReceiptCommand(shift.Id, Admin, null,
            new[] { new ReceiptLineInput(cola.Id, 10, 12m, null) }));

        Assert.True(result.IsSuccess, result.Error);
        Assert.Equal(StockReceiptPaymentTerms.PaidInCash, Assert.Single(receipts.Saved).PaymentTerms);
        Assert.Equal(380m, shift.ExpectedCash);
        Assert.Empty(draws.Added);
    }

    // ---- One mode per receipt --------------------------------------------------------------------------------------

    [Fact]
    public void TheOlderFlagsStillMeanWhatTheyMeant()
    {
        var id = Guid.NewGuid();

        Assert.Equal(StockReceiptPaymentTerms.PaidInCash,
            StockReceiptHandler.ResolvePaymentTerms(new CreateReceiptCommand(id, Staff, null, Array.Empty<ReceiptLineInput>())).Value);
        Assert.Equal(StockReceiptPaymentTerms.OnCredit,
            StockReceiptHandler.ResolvePaymentTerms(new CreateReceiptCommand(id, Staff, "مصطفى", Array.Empty<ReceiptLineInput>(), OnCredit: true)).Value);
        Assert.Equal(StockReceiptPaymentTerms.Opening,
            StockReceiptHandler.ResolvePaymentTerms(new CreateReceiptCommand(id, Admin, null, Array.Empty<ReceiptLineInput>(), IsOpening: true)).Value);
        Assert.Equal(StockReceiptPaymentTerms.PaidFromTreasury,
            StockReceiptHandler.ResolvePaymentTerms(new CreateReceiptCommand(id, Admin, null, Array.Empty<ReceiptLineInput>(),
                PaymentTerms: StockReceiptPaymentTerms.PaidFromTreasury)).Value);
    }

    [Fact]
    public void AModeThatContradictsAFlagIsRefused_RatherThanQuietlyGuessed()
    {
        var id = Guid.NewGuid();

        var creditAndTreasury = StockReceiptHandler.ResolvePaymentTerms(new CreateReceiptCommand(id, Admin, "مصطفى",
            Array.Empty<ReceiptLineInput>(), OnCredit: true, PaymentTerms: StockReceiptPaymentTerms.PaidFromTreasury));
        var openingAndCredit = StockReceiptHandler.ResolvePaymentTerms(new CreateReceiptCommand(id, Admin, null,
            Array.Empty<ReceiptLineInput>(), OnCredit: true, IsOpening: true));

        Assert.False(creditAndTreasury.IsSuccess);
        Assert.False(openingAndCredit.IsSuccess);
    }
}
