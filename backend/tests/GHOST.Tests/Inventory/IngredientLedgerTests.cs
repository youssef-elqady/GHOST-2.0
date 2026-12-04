using GHOST.Application.Inventory;
using GHOST.Domain.Enums;

namespace GHOST.Tests.Inventory;

/// <summary>
/// The movement ledger of one ingredient (owner's gap of 4 Dec 2026): deliveries in, consumption out per sale, adjustments,
/// and the running balance after each row. The handler only reads and shapes the append-only rows.
/// </summary>
public sealed class IngredientLedgerTests
{
    private static readonly Guid IngredientId = Guid.NewGuid();
    private static readonly Guid UserA = Guid.NewGuid();
    private static readonly DateTimeOffset T0 = new(2026, 12, 3, 10, 0, 0, TimeSpan.Zero);

    private sealed class FakeStore : IIngredientLedgerStore
    {
        public IngredientLedgerSource? Source { get; init; }
        public Task<IngredientLedgerSource?> ReadAsync(Guid ingredientId, DateTimeOffset? from, DateTimeOffset? to, CancellationToken cancellationToken = default)
            => Task.FromResult(Source);
    }

    private static IngredientLedgerSourceRow Row(
        StockMovementType type, decimal delta, decimal balance, int minute, string reason = "x",
        string? sourceType = null, string? sale = null, string? invoice = null, string? supplier = null)
        => new(Guid.NewGuid(), type, delta, balance, UserA, "أحمد", reason, sourceType, Guid.NewGuid(), sale, invoice, supplier, T0.AddMinutes(minute));

    private static IngredientLedgerSource Source(decimal opening, params IngredientLedgerSourceRow[] rows)
        => new(IngredientId, "لبن", "مل", "كرتونة", 1000m, rows.Length == 0 ? opening : rows.OrderBy(r => r.CreatedAt).Last().BalanceAfter, opening, rows, false);

    private static IngredientLedgerHandler Handler(IngredientLedgerSource? source) => new(new FakeStore { Source = source });

    [Fact]
    public async Task Unknown_ingredient_gives_no_ledger()
    {
        Assert.Null(await Handler(null).GetAsync(Guid.NewGuid(), null, null));
    }

    [Fact]
    public async Task Rows_come_newest_first_with_the_stored_balance_after_each()
    {
        var delivery = Row(StockMovementType.Purchase, 5000m, 5000m, 0, "Stock receipt", "StockReceipt", invoice: "INV-9");
        var sale = Row(StockMovementType.RecipeConsumption, -250m, 4750m, 5, "Sale 2026-0001", "Sale", sale: "2026-0001");
        var ledger = await Handler(Source(0m, sale, delivery)).GetAsync(IngredientId, null, null);

        Assert.NotNull(ledger);
        Assert.Equal(new[] { 4750m, 5000m }, ledger!.Rows.Select(r => r.BalanceAfter).ToArray());
        Assert.Equal(4750m, ledger.ClosingBalance);
        Assert.Equal(5000m, ledger.TotalIn);
        Assert.Equal(250m, ledger.TotalOut);
    }

    [Fact]
    public async Task A_delivery_is_a_delivery_a_sale_is_a_deduction_and_a_stocktake_is_an_adjustment()
    {
        var rows = new[]
        {
            Row(StockMovementType.Purchase, 1000m, 1000m, 0),
            Row(StockMovementType.RecipeConsumption, -100m, 900m, 1, sourceType: "Sale"),
            Row(StockMovementType.StocktakeAdjustment, -50m, 850m, 2),
            Row(StockMovementType.Waste, -10m, 840m, 3),
        };
        var ledger = await Handler(Source(0m, rows)).GetAsync(IngredientId, null, null);

        var kinds = ledger!.Rows.OrderBy(r => r.At).Select(r => r.Kind).ToArray();
        Assert.Equal(new[] { "Delivery", "SaleDeduction", "Adjustment", "Adjustment" }, kinds);
    }

    [Fact]
    public async Task A_staff_drink_is_not_called_a_sale()
    {
        var row = Row(StockMovementType.RecipeConsumption, -200m, 800m, 0, "Staff consumption", "StaffConsumption");
        var ledger = await Handler(Source(1000m, row)).GetAsync(IngredientId, null, null);

        Assert.Equal("StaffUse", Assert.Single(ledger!.Rows).Kind);
    }

    [Fact]
    public async Task Quantity_is_shown_in_packs_when_the_ingredient_has_a_pack()
    {
        var row = Row(StockMovementType.Purchase, 4000m, 4000m, 0);
        var ledger = await Handler(Source(0m, row)).GetAsync(IngredientId, null, null);

        var shown = Assert.Single(ledger!.Rows);
        Assert.Equal(4000m, shown.Quantity);
        Assert.Equal(4m, shown.QuantityInPacks);
        Assert.Equal(4m, shown.BalanceAfterInPacks);
    }

    [Fact]
    public async Task No_pack_means_no_pack_figures()
    {
        var source = Source(0m, Row(StockMovementType.Purchase, 500m, 500m, 0)) with { PackName = null, PackSize = null };
        var ledger = await Handler(source).GetAsync(IngredientId, null, null);

        Assert.Null(Assert.Single(ledger!.Rows).QuantityInPacks);
    }

    [Fact]
    public async Task Reference_is_the_sale_number_the_invoice_or_else_the_reason()
    {
        Assert.Equal(("Sale", "2026-0007"), IngredientLedgerHandler.ReferenceOf(Row(StockMovementType.RecipeConsumption, -1m, 1m, 0, "Sale 2026-0007", "Sale", sale: "2026-0007")));
        Assert.Equal(("Invoice", "INV-9"), IngredientLedgerHandler.ReferenceOf(Row(StockMovementType.Purchase, 1m, 1m, 0, "Stock receipt", "StockReceipt", invoice: "INV-9", supplier: "مورد")));
        Assert.Equal(("Supplier", "مورد"), IngredientLedgerHandler.ReferenceOf(Row(StockMovementType.Purchase, 1m, 1m, 0, "Stock receipt", "StockReceipt", supplier: "مورد")));
        Assert.Equal(("Reason", "جرد آخر الشهر"), IngredientLedgerHandler.ReferenceOf(Row(StockMovementType.StocktakeAdjustment, -1m, 1m, 0, "جرد آخر الشهر")));
        await Task.CompletedTask;
    }

    [Fact]
    public async Task An_empty_range_still_reports_the_balance_it_opens_and_closes_at()
    {
        var ledger = await Handler(Source(3200m)).GetAsync(IngredientId, T0, T0.AddDays(1));

        Assert.Empty(ledger!.Rows);
        Assert.Equal(3200m, ledger.OpeningBalance);
        Assert.Equal(3200m, ledger.ClosingBalance);
    }

    [Fact]
    public async Task Rows_carry_who_did_it()
    {
        var ledger = await Handler(Source(0m, Row(StockMovementType.Purchase, 1m, 1m, 0))).GetAsync(IngredientId, null, null);

        Assert.Equal("أحمد", Assert.Single(ledger!.Rows).UserName);
    }

    [Fact]
    public async Task Movements_at_the_same_instant_are_shown_in_the_order_their_balances_chain()
    {
        // One sale whose recipe names the ingredient on two lines: same instant, 1000 -> 900 -> 850. The store may hand them in any order.
        var first = Row(StockMovementType.RecipeConsumption, -100m, 900m, 5, "Sale 2026-0002", "Sale", sale: "2026-0002");
        var second = Row(StockMovementType.RecipeConsumption, -50m, 850m, 5, "Sale 2026-0002", "Sale", sale: "2026-0002");
        var before = Row(StockMovementType.Purchase, 1000m, 1000m, 0);

        foreach (var order in new[] { new[] { before, first, second }, new[] { before, second, first }, new[] { second, first, before } })
        {
            var ledger = await Handler(Source(0m, order)).GetAsync(IngredientId, null, null);

            var oldestFirst = ledger!.Rows.Reverse().ToList();
            decimal previous = 0m;
            foreach (var row in oldestFirst)
            {
                Assert.Equal(row.BalanceAfter, previous + row.Quantity);
                previous = row.BalanceAfter;
            }
            Assert.Equal(850m, ledger.Rows[0].BalanceAfter);
            Assert.Equal(850m, ledger.ClosingBalance);
        }
    }
}
