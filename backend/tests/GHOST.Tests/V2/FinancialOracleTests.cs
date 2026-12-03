using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Domain.Exceptions;
using GHOST.Domain.Services;

namespace GHOST.Tests.V2;

/// <summary>
/// Independent financial oracle (audit part 1). Every expectation is computed by hand from the
/// documented rules (BD-04 session billing, BD-13 whole-EGP invoices, per-kind discount caps),
/// never by reusing the application's own helpers in the assertion. Domain level; the DB-level
/// twins of these scenarios run in GHOST.SqlServer.Tests on CI.
/// </summary>
public sealed class FinancialOracleTests
{
    private static readonly Guid Staff = Guid.NewGuid();
    private static readonly Guid Admin = Guid.NewGuid();

    private static Shift OpenShift(decimal opening = 100m)
        => new BusinessDay(new DateOnly(2026, 12, 3)).OpenShift(Staff, opening);

    private static Product Stocked(string name, decimal price, decimal qty, decimal cost = 5m)
    {
        var p = Product.CreateActive(name, null, null, "Drinks", "can", price, Admin);
        p.ApplyMovement(StockMovementType.Purchase, qty, Admin, "seed", unitCost: cost);
        return p;
    }

    // ---------- A. Session billing oracle (BD-04: per-second, rate snapshot per segment, one ceiling at the end)

    [Fact]
    public void Oracle_SessionBilling_OneHour23m45s_At40_CeilsOnceTo56()
    {
        // hand-computed: 5025s / 3600 * 40 = 55.83333... -> ceiling = 56
        var total = SessionBillingCalculator.CalculateTotalAmount(new[]
        {
            (TimeSpan.FromSeconds(5025), 40m),
        });
        Assert.Equal(56m, total);
    }

    [Fact]
    public void Oracle_SessionBilling_TwoRateSegments_SumExact_NoCeilingInflation()
    {
        // 30 min @ 40 = 20.00; 30 min @ 60 = 30.00; raw 50.00 -> ceiling 50 (must NOT become 51)
        var total = SessionBillingCalculator.CalculateTotalAmount(new[]
        {
            (TimeSpan.FromMinutes(30), 40m),
            (TimeSpan.FromMinutes(30), 60m),
        });
        Assert.Equal(50m, total);
    }

    [Fact]
    public void Oracle_SessionBilling_CeilingAppliesOnceAcrossSegments_NotPerSegment()
    {
        // two 10.1-EGP segments: per-segment ceiling would give 11+11=22; correct is ceiling(20.2)=21
        var total = SessionBillingCalculator.CalculateTotalAmount(new[]
        {
            (TimeSpan.FromMinutes(15.15), 40m),   // 0.2525h * 40 = 10.1
            (TimeSpan.FromMinutes(15.15), 40m),
        });
        Assert.Equal(21m, total);
    }

    [Fact]
    public void Oracle_SessionBilling_OneSecond_AnyRate_ChargesOneEgp_MinimumChargeIsTheCeiling()
    {
        // 1s @ 90/h = 0.025 -> ceiling = 1. There is no free second and no configured minimum beyond the ceiling.
        var total = SessionBillingCalculator.CalculateTotalAmount(new[]
        {
            (TimeSpan.FromSeconds(1), 90m),
        });
        Assert.Equal(1m, total);
    }

    [Fact]
    public void Oracle_SessionBilling_ZeroBillableTime_ChargesZero()
    {
        var total = SessionBillingCalculator.CalculateTotalAmount(new[]
        {
            (TimeSpan.Zero, 40m),
        });
        Assert.Equal(0m, total);
    }

    [Fact]
    public void Oracle_SessionBilling_RejectsNegativeDurationAndNonPositiveRate()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            SessionBillingCalculator.CalculateTotalAmount(new[] { (TimeSpan.FromMinutes(-1), 40m) }));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            SessionBillingCalculator.CalculateTotalAmount(new[] { (TimeSpan.FromMinutes(1), 0m) }));
    }

    // ---------- B. Product sale oracle (BD-13: whole-EGP invoice totals; price/cost snapshots)

    [Fact]
    public void Oracle_Sale_ExactBasket_DrawerStockAndSnapshots()
    {
        var shift = OpenShift(100m);
        var cola = Stocked("Cola", 15m, 10);
        // hand-computed: 2 x 15 = 30.00 (whole) -> drawer 100 + 30 = 130, stock 10 -> 8
        var sale = Sale.CheckoutCash(shift, Staff, "GS-2026-00001", new[] { new Sale.ProductLine(cola, 2) }, null, null, "oracle-k1");

        Assert.Equal(30m, sale.Total);
        Assert.Equal(0m, sale.DiscountAmount);
        Assert.Equal(130m, shift.ExpectedCash);
        Assert.Equal(8m, cola.StockQuantity);
        Assert.Equal(15m, sale.Items.Single().UnitPrice);
        Assert.Equal(SaleStatus.Paid, sale.Status);
    }

    [Fact]
    public void Oracle_Sale_FractionalTotal_IsRejected_AndNothingMoves()
    {
        var shift = OpenShift(100m);
        var cola = Stocked("Cola", 5m, 10);
        // 1.5 x 5 = 7.50 -> not a whole EGP -> BD-13 refuses the invoice entirely
        var ex = Assert.Throws<BusinessRuleValidationException>(() =>
            Sale.CheckoutCash(shift, Staff, "GS-1", new[] { new Sale.ProductLine(cola, 1.5m) }, null, null, null));
        Assert.Contains("whole number of EGP", ex.Message);
        Assert.Equal(10m, cola.StockQuantity);
        Assert.Equal(100m, shift.ExpectedCash);
    }

    [Fact]
    public void Oracle_Sale_PriceChangeAfterSale_DoesNotRetroactivelyChangeInvoice()
    {
        var shift = OpenShift();
        var cola = Stocked("Cola", 20m, 10);
        var sale = Sale.CheckoutCash(shift, Staff, "GS-1", new[] { new Sale.ProductLine(cola, 2) }, null, null, null);
        Assert.Equal(40m, sale.Total);

        cola.SetSalePrice(25m, Admin, "new price"); // price change AFTER the sale
        Assert.Equal(20m, sale.Items.Single().UnitPrice); // invoice keeps its snapshot
        Assert.Equal(40m, sale.Total);
    }

    [Fact]
    public void Oracle_Sale_RejectsZeroNegativeAndOverPreciseQuantities()
    {
        var shift = OpenShift();
        var cola = Stocked("Cola", 10m, 10);
        Assert.Throws<BusinessRuleValidationException>(() =>
            Sale.CheckoutCash(shift, Staff, "GS-1", new[] { new Sale.ProductLine(cola, 0) }, null, null, null));
        Assert.Throws<BusinessRuleValidationException>(() =>
            Sale.CheckoutCash(shift, Staff, "GS-1", new[] { new Sale.ProductLine(cola, -2) }, null, null, null));
        Assert.Throws<BusinessRuleValidationException>(() =>
            Sale.CheckoutCash(shift, Staff, "GS-1", new[] { new Sale.ProductLine(cola, 1.2345m) }, null, null, null));
        Assert.Equal(100m, shift.ExpectedCash);
    }

    [Fact]
    public void Oracle_Sale_InsufficientStock_RefusedAtomically()
    {
        var shift = OpenShift(100m);
        var cola = Stocked("Cola", 20m, 2);
        Assert.Throws<BusinessRuleValidationException>(() =>
            Sale.CheckoutCash(shift, Staff, "GS-1", new[] { new Sale.ProductLine(cola, 3) }, null, null, null));
        Assert.Equal(2m, cola.StockQuantity);
        Assert.Equal(100m, shift.ExpectedCash);
    }

    // ---------- C. Discount oracle (caps: products 10% / gaming 50% by default setting; percent rounds DOWN)

    private static Sale.DiscountInput Percent(decimal value, decimal maxProduct = 10m, decimal maxGaming = 50m)
        => new(DiscountType.Percent, value, "regular customer", Admin, maxProduct, maxGaming, AllowZeroTotal: false);

    [Fact]
    public void Oracle_Discount_TenPercentOn100Products_Is10_Total90()
    {
        var shift = OpenShift();
        var a = Stocked("A", 50m, 10);
        var b = Stocked("B", 50m, 10);
        var sale = Sale.CheckoutCash(shift, Staff, "GS-1",
            new[] { new Sale.ProductLine(a, 1), new Sale.ProductLine(b, 1) }, null, Percent(10m), null);
        Assert.Equal(10m, sale.DiscountAmount);
        Assert.Equal(90m, sale.Total);
        Assert.Equal(190m, shift.ExpectedCash);
    }

    [Fact]
    public void Oracle_Discount_PercentRoundsDown_ToKeepWholeTotal()
    {
        // 33% of 101 = 33.33 -> floor = 33 -> total 68
        var amount = Sale.ComputeDiscountAmount(Percent(33m, 100m, 100m), 101m, 101m, 0m);
        Assert.Equal(33m, amount);
    }

    [Fact]
    public void Oracle_Discount_AboveProductCap_Refused()
    {
        // 15% of 100 products = 15 > cap 10 -> refused, and the message states the cap
        var ex = Assert.Throws<BusinessRuleValidationException>(() =>
            Sale.ComputeDiscountAmount(Percent(15m), 100m, 100m, 0m));
        Assert.Contains("10%", ex.Message);
    }

    [Fact]
    public void Oracle_Discount_MixedInvoice_CapIsPerKind()
    {
        // products 100 (cap 10% -> 10) + gaming 50 (cap 50% -> 25) -> max 35
        Assert.Equal(35m, Sale.MaxAllowedDiscount(100m, 50m, 10m, 50m));
        // a 20% overall discount on 150 = 30 <= 35 -> allowed
        Assert.Equal(30m, Sale.ComputeDiscountAmount(Percent(20m), 150m, 100m, 50m));
        // a 25% overall discount = 37.5 -> floor 37 > 35 -> refused
        Assert.Throws<BusinessRuleValidationException>(() =>
            Sale.ComputeDiscountAmount(Percent(25m), 150m, 100m, 50m));
    }

    [Fact]
    public void Oracle_Discount_RequiresAdminApprovalReasonAndPositiveValue()
    {
        Assert.Throws<BusinessRuleValidationException>(() =>
            Sale.ComputeDiscountAmount(new Sale.DiscountInput(DiscountType.Percent, 10m, "x", Guid.Empty, 10m, 50m, false), 100m, 100m, 0m));
        Assert.Throws<BusinessRuleValidationException>(() =>
            Sale.ComputeDiscountAmount(new Sale.DiscountInput(DiscountType.Percent, 10m, " ", Admin, 10m, 50m, false), 100m, 100m, 0m));
        Assert.Throws<BusinessRuleValidationException>(() =>
            Sale.ComputeDiscountAmount(new Sale.DiscountInput(DiscountType.Percent, 0m, "x", Admin, 10m, 50m, false), 100m, 100m, 0m));
    }

    [Fact]
    public void Oracle_Discount_ZeroTotal_RefusedUnlessSettingAllows()
    {
        Assert.Throws<BusinessRuleValidationException>(() =>
            Sale.ComputeDiscountAmount(new Sale.DiscountInput(DiscountType.Fixed, 100m, "comp", Admin, 100m, 100m, AllowZeroTotal: false), 100m, 100m, 0m));
        Assert.Equal(100m, Sale.ComputeDiscountAmount(new Sale.DiscountInput(DiscountType.Fixed, 100m, "comp", Admin, 100m, 100m, AllowZeroTotal: true), 100m, 100m, 0m));
    }

    // ---------- D. Debt oracle (revenue = cash collected; the remainder is recorded, not lost)

    [Fact]
    public void Oracle_Debt_PartialPayment_CashIsWhatWasCollected_DebtIsTheRest()
    {
        var shift = OpenShift();
        var cola = Stocked("Cola", 25m, 10);
        // 2 x 25 = 50; customer pays 30 -> cash +30, debt 20
        var sale = Sale.CheckoutCash(shift, Staff, "GS-1", new[] { new Sale.ProductLine(cola, 2) },
            null, null, null, amountReceived: 30m, debtCustomerName: "Mahmoud", allowDebt: true);

        Assert.Equal(50m, sale.Total);
        Assert.Equal(30m, sale.PaidTotal);
        Assert.Equal(20m, sale.DebtAmount);
        Assert.Equal(130m, shift.ExpectedCash); // only the collected 30 enters the drawer
    }

    [Fact]
    public void Oracle_Debt_ShortPaymentWithoutDebtConsent_Refused()
    {
        var shift = OpenShift();
        var cola = Stocked("Cola", 25m, 10);
        Assert.Throws<BusinessRuleValidationException>(() =>
            Sale.CheckoutCash(shift, Staff, "GS-1", new[] { new Sale.ProductLine(cola, 2) },
                null, null, null, amountReceived: 30m, debtCustomerName: "Mahmoud", allowDebt: false));
        Assert.Equal(100m, shift.ExpectedCash);
    }

    // ---------- E. Refund oracle (cash returns from the shift open NOW; no double refund)

    [Fact]
    public void Oracle_Refund_PaidInvoice_ReturnsCashFromCurrentShift_RestoresStockOnce()
    {
        var day = new BusinessDay(new DateOnly(2026, 12, 3));
        var saleShift = day.OpenShift(Staff, 100m);
        var cola = Stocked("Cola", 20m, 10);
        var sale = Sale.CheckoutCash(saleShift, Staff, "GS-1", new[] { new Sale.ProductLine(cola, 2) }, null, null, null);
        Assert.Equal(140m, saleShift.ExpectedCash);
        Assert.Equal(8m, cola.StockQuantity);

        var products = new Dictionary<Guid, Product> { [cola.Id] = cola };
        sale.RefundAll(Admin, "customer complaint", returnToStock: true, saleShift, products);

        Assert.Equal(SaleStatus.Refunded, sale.Status);
        Assert.Equal(100m, saleShift.ExpectedCash); // 40 returned
        Assert.Equal(10m, cola.StockQuantity);      // stock restored exactly once
        Assert.Single(sale.Refunds);

        // a second refund of the same invoice is impossible
        Assert.Throws<BusinessRuleValidationException>(() =>
            sale.RefundAll(Admin, "again", true, saleShift, products));
        Assert.Equal(100m, saleShift.ExpectedCash);
        Assert.Equal(10m, cola.StockQuantity);
    }

    [Fact]
    public void Oracle_Refund_WithoutOpenShift_RefusedBeforeAnythingMoves()
    {
        var day = new BusinessDay(new DateOnly(2026, 12, 3));
        var saleShift = day.OpenShift(Staff, 100m);
        var cola = Stocked("Cola", 20m, 10);
        var sale = Sale.CheckoutCash(saleShift, Staff, "GS-1", new[] { new Sale.ProductLine(cola, 2) }, null, null, null);
        saleShift.Close(140m, null); // close it: no open shift remains

        var products = new Dictionary<Guid, Product> { [cola.Id] = cola };
        Assert.Throws<BusinessRuleValidationException>(() =>
            sale.RefundAll(Admin, "too late", true, saleShift, products));
        Assert.Equal(SaleStatus.Paid, sale.Status);
        Assert.Equal(8m, cola.StockQuantity);
    }
}
