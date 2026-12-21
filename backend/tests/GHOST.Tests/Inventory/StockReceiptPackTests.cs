using GHOST.Application.Abstractions.Auditing;
using GHOST.Application.Abstractions.Persistence;
using GHOST.Application.Inventory;
using GHOST.Domain.Entities;
using GHOST.Domain.Enums;

namespace GHOST.Tests.Inventory;

/// <summary>
/// Receiving by the pack (owner, 3 Dec 2026): the screen takes the number of packs and the cost of one pack, and the
/// stock moves in the base unit. The cost per base unit is the line total divided by the converted quantity, once.
/// </summary>
public sealed class StockReceiptPackTests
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

    private sealed class FakeShifts(Shift shift) : IShiftRepository
    {
        public Task<Shift?> GetWithCashAsync(Guid id, CancellationToken ct = default) => Task.FromResult<Shift?>(shift);
        public Task<Shift?> GetAsync(Guid id, CancellationToken ct = default) => Task.FromResult<Shift?>(shift);
        public Task<IReadOnlyList<Shift>> GetOpenShiftsWithCashAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<Shift>>(new[] { shift });
        public Task<IReadOnlyList<Shift>> GetOpenShiftsForUserWithCashAsync(Guid staffId, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<Shift>>(new[] { shift });
        public Task<bool> HandoverExistsAsync(Guid shiftId, Guid handoverToUserId, CancellationToken ct = default) => Task.FromResult(false);
        public Task AddHandoverAsync(ShiftHandover handover, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class FakeProducts(params Product[] products) : IProductRepository
    {
        public Task<Product?> GetAsync(Guid id, CancellationToken ct = default) => Task.FromResult(products.FirstOrDefault(p => p.Id == id));
        public Task<Product?> GetByBarcodeAsync(string b, CancellationToken ct = default) => Task.FromResult<Product?>(null);
        public Task<bool> BarcodeExistsAsync(string b, CancellationToken ct = default) => Task.FromResult(false);
        public Task<IReadOnlyList<Product>> ListAsync(ProductStatus? s, string? q, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<Product>>(products);
        public Task<IReadOnlyList<StockMovement>> GetMovementsAsync(Guid id, int take, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<StockMovement>>(Array.Empty<StockMovement>());
        public Task<IReadOnlyList<Product>> GetManyAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<Product>>(products.Where(p => ids.Contains(p.Id)).ToList());
        public Task<IReadOnlyDictionary<Guid, decimal>> GetCorrectedQuantitiesAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyDictionary<Guid, decimal>>(new Dictionary<Guid, decimal>());
        public Task AddAsync(Product p, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class NoAudit : IAuditTrail
    {
        public void Record(Guid actorUserId, string action, string entityType, string entityId, string? newValuesJson = null) { }
    }

    private static (StockReceiptHandler Handler, FakeReceipts Receipts, Shift Shift, Product Milk) Build(decimal? packSize = 1000m, Product[]? extra = null)
    {
        var shift = new BusinessDay(new DateOnly(2026, 12, 3)).OpenShift(Staff, 5000m);
        var milk = Product.CreateIngredient("لبن سائل", "مل", Admin);
        if (packSize is { } size) milk.SetPack("كرتونة", size);
        var receipts = new FakeReceipts();
        var handler = new StockReceiptHandler(receipts, new FakeProducts([milk, .. (extra ?? [])]), new FakeShifts(shift),
            new FakeUnitOfWork(receipts), new NoAudit(), StockGates.Open);
        return (handler, receipts, shift, milk);
    }

    [Fact]
    public async Task Two_cartons_of_a_thousand_millilitres_move_two_thousand_millilitres()
    {
        var (handler, receipts, shift, milk) = Build();

        var result = await handler.CreateAsync(new CreateReceiptCommand(shift.Id, Staff, "مورد",
            new[] { new ReceiptLineInput(milk.Id, 0m, 0m, null, Packs: 2m, PackCost: 60m) }, OnCredit: true));

        Assert.True(result.IsSuccess, result.Error);
        Assert.Equal(2000m, milk.StockQuantity);
        // 120.00 for 2000 ml is 0.0600 a millilitre: the line total divided by the converted quantity, once.
        Assert.Equal(0.0600m, milk.AvgCost);
        Assert.Equal(120m, Assert.Single(receipts.Saved).TotalCost);
    }

    [Fact]
    public async Task The_cost_per_base_unit_is_the_line_total_divided_by_the_converted_quantity()
    {
        var (handler, _, shift, milk) = Build(packSize: 900m);

        var result = await handler.CreateAsync(new CreateReceiptCommand(shift.Id, Staff, "مورد",
            new[] { new ReceiptLineInput(milk.Id, 0m, 0m, null, Packs: 3m, PackCost: 100m) }, OnCredit: true));

        Assert.True(result.IsSuccess, result.Error);
        Assert.Equal(2700m, milk.StockQuantity);
        // 300.00 / 2700 ml = 0.111111… → 0.1111 at four decimals, the same rounding the average cost uses.
        Assert.Equal(0.1111m, milk.AvgCost);
    }

    [Fact]
    public async Task An_item_without_a_pack_size_cannot_be_received_by_the_pack()
    {
        var (handler, receipts, shift, milk) = Build(packSize: null);

        var result = await handler.CreateAsync(new CreateReceiptCommand(shift.Id, Staff, "مورد",
            new[] { new ReceiptLineInput(milk.Id, 0m, 0m, null, Packs: 1m, PackCost: 60m) }, OnCredit: true));

        Assert.False(result.IsSuccess);
        Assert.Contains("no pack size", result.Error);
        Assert.Empty(receipts.Saved);
        Assert.Equal(0m, milk.StockQuantity);
    }

    [Fact]
    public async Task A_loose_item_is_received_as_its_net_weight_with_the_total_paid()
    {
        var banana = Product.CreateIngredient("موز", "جم", Admin);
        var (handler, _, shift, _) = Build(extra: [banana]);

        // 2 kg arrived, 1.6 kg usable after peeling, 40.00 paid: the cost per usable gram carries the peel.
        var result = await handler.CreateAsync(new CreateReceiptCommand(shift.Id, Staff, "مورد",
            new[] { new ReceiptLineInput(banana.Id, 1600m, 0m, null, TotalCost: 40m) }, OnCredit: true));

        Assert.True(result.IsSuccess, result.Error);
        Assert.Equal(1600m, banana.StockQuantity);
        Assert.Equal(0.0250m, banana.AvgCost);
    }

    [Fact]
    public async Task A_receipt_line_still_works_in_base_units_without_packs()
    {
        var (handler, _, shift, milk) = Build();

        var result = await handler.CreateAsync(new CreateReceiptCommand(shift.Id, Staff, "مورد",
            new[] { new ReceiptLineInput(milk.Id, 500m, 0.05m, null) }, OnCredit: true));

        Assert.True(result.IsSuccess, result.Error);
        Assert.Equal(500m, milk.StockQuantity);
        Assert.Equal(0.0500m, milk.AvgCost);
    }
}
