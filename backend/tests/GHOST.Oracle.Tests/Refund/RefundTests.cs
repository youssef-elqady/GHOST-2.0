using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Domain.Exceptions;
using GHOST.Oracle;
using GHOST.Oracle.Tests.Support;

namespace GHOST.Oracle.Tests.Refund;

/// <summary>
/// Refund rules, category "Refund": products only, five minutes, own invoice in the cashier's own open shift, cash out
/// of the shift that is open now, stock back only when the admin says so, and never twice.
/// </summary>
public sealed class RefundTests
{
    private static (Shift Shift, Product Product, Sale Sale) PaidSale(decimal price = 20m, decimal quantity = 2m)
    {
        var shift = TestWorld.OpenShift(0m);
        var product = TestWorld.Sellable("كولا", price, stock: 10);
        var sale = TestWorld.Checkout(shift, (product, quantity));
        return (shift, product, sale);
    }

    [Fact]
    public void A_staff_refund_exactly_at_the_five_minute_edge_is_allowed()
    {
        var (shift, _, sale) = PaidSale();
        sale.EnsureStaffRefundAllowed(TestWorld.Staff, shift, sale.PaidAt!.Value.Add(PolicyRules.RefundWindow));
        Assert.True(PolicyRules.StaffRefundAllowed(true, true, true, PolicyRules.RefundWindow, PolicyRules.RefundWindow));
    }

    [Fact]
    public void A_staff_refund_one_second_after_the_window_is_refused()
    {
        var (shift, _, sale) = PaidSale();
        Assert.Throws<BusinessRuleValidationException>(() =>
            sale.EnsureStaffRefundAllowed(TestWorld.Staff, shift, sale.PaidAt!.Value.Add(PolicyRules.RefundWindow).AddSeconds(1)));
        Assert.False(PolicyRules.StaffRefundAllowed(true, true, true,
            PolicyRules.RefundWindow.Add(TimeSpan.FromSeconds(1)), PolicyRules.RefundWindow));
    }

    [Fact]
    public void A_staff_refund_of_someone_elses_invoice_or_in_another_shift_is_refused()
    {
        var (shift, _, sale) = PaidSale();
        var now = sale.PaidAt!.Value.AddMinutes(1);

        Assert.Throws<BusinessRuleValidationException>(() => sale.EnsureStaffRefundAllowed(TestWorld.OtherStaff, shift, now));

        var otherShift = new BusinessDay(new DateOnly(2026, 12, 6)).OpenShift(TestWorld.OtherStaff, 100m);
        Assert.Throws<BusinessRuleValidationException>(() => sale.EnsureStaffRefundAllowed(TestWorld.Staff, otherShift, now));
    }

    [Fact]
    public void A_staff_refund_of_an_invoice_with_play_time_is_refused()
    {
        var shift = TestWorld.OpenShift(0m);
        var session = new GHOST.Domain.Entities.Session(shift.Id, Guid.NewGuid(), PlayType.Single, 40m, 60);
        session.CloseAtTimeLimit(shift.Id, session.StartedAt.AddMinutes(61));
        var sale = Sale.CheckoutCash(shift, TestWorld.Staff, "GS-1", Array.Empty<Sale.ProductLine>(),
            new Sale.GamingLine(session, "لعب"), null, null);

        Assert.Throws<BusinessRuleValidationException>(() =>
            sale.EnsureStaffRefundAllowed(TestWorld.Staff, shift, sale.PaidAt!.Value.AddMinutes(1)));
    }

    [Fact]
    public void An_admin_refund_returns_the_cash_and_puts_the_goods_back_once()
    {
        var (shift, product, sale) = PaidSale();
        var products = new Dictionary<Guid, Product> { [product.Id] = product };

        sale.RefundAll(TestWorld.Admin, "العميل غيّر رأيه", returnToStock: true, shift, products);

        Assert.Equal(SaleStatus.Refunded, sale.Status);
        Assert.Equal(0m, shift.ExpectedCash);
        Assert.Equal(10m, product.StockQuantity);
        Assert.Single(sale.Refunds);
        Assert.Equal(sale.PaidTotal, sale.Refunds.Single().Amount);

        Assert.Throws<BusinessRuleValidationException>(() =>
            sale.RefundAll(TestWorld.Admin, "مرة تانية", returnToStock: true, shift, products));
        Assert.Equal(10m, product.StockQuantity);
    }

    [Fact]
    public void A_refund_without_return_to_stock_leaves_the_shelf_alone()
    {
        var (shift, product, sale) = PaidSale();
        sale.RefundAll(TestWorld.Admin, "منتج تالف", returnToStock: false, shift,
            new Dictionary<Guid, Product> { [product.Id] = product });

        Assert.Equal(8m, product.StockQuantity);
        Assert.False(sale.Refunds.Single().ReturnedToStock);
        Assert.Equal(0m, shift.ExpectedCash);
    }

    [Fact]
    public void A_refund_needs_an_open_shift_a_reason_and_a_reason_under_500_characters()
    {
        var (shift, product, sale) = PaidSale();
        var products = new Dictionary<Guid, Product> { [product.Id] = product };

        Assert.Throws<BusinessRuleValidationException>(() =>
            sale.RefundAll(TestWorld.Admin, " ", returnToStock: false, shift, products));
        Assert.Throws<BusinessRuleValidationException>(() =>
            sale.RefundAll(TestWorld.Admin, new string('x', 501), returnToStock: false, shift, products));

        var closed = new BusinessDay(new DateOnly(2026, 12, 5)).OpenShift(TestWorld.Staff, 0m);
        closed.Close(0m, null);
        Assert.Throws<BusinessRuleValidationException>(() =>
            sale.RefundAll(TestWorld.Admin, "بعد الإغلاق", returnToStock: false, closed, products));

        Assert.Equal(SaleStatus.Paid, sale.Status);
        Assert.Equal(8m, product.StockQuantity);
    }

    [Fact]
    public void A_refund_posts_to_the_shift_that_is_open_now_not_the_original_one()
    {
        var (saleShift, product, sale) = PaidSale();
        var todayShift = new BusinessDay(new DateOnly(2026, 12, 6)).OpenShift(TestWorld.OtherStaff, 100m);

        sale.RefundAll(TestWorld.Admin, "استرجاع", returnToStock: false, todayShift,
            new Dictionary<Guid, Product> { [product.Id] = product });

        Assert.Equal(60m, todayShift.ExpectedCash);   // 100 - 40
        Assert.Equal(40m, saleShift.ExpectedCash);    // the sale's own shift is untouched
        Assert.Equal(todayShift.Id, sale.Refunds.Single().ShiftId);
    }

    [Fact]
    public void An_invoice_with_debt_payments_cannot_be_refunded()
    {
        var shift = TestWorld.OpenShift(0m);
        var product = TestWorld.Sellable("كولا", 25m, stock: 10);
        var sale = Sale.CheckoutCash(shift, TestWorld.Staff, "GS-1", new[] { new Sale.ProductLine(product, 2) },
            null, null, null, amountReceived: 30m, debtCustomerName: "أحمد", allowDebt: true);
        sale.ApplyDebtPayment(5m);

        Assert.Throws<BusinessRuleValidationException>(() =>
            sale.RefundAll(TestWorld.Admin, "استرجاع", returnToStock: false, shift,
                new Dictionary<Guid, Product> { [product.Id] = product }));
    }

    [Fact]
    public void A_partly_paid_invoice_refunds_only_the_cash_that_was_collected()
    {
        var shift = TestWorld.OpenShift(0m);
        var product = TestWorld.Sellable("كولا", 25m, stock: 10);
        var sale = Sale.CheckoutCash(shift, TestWorld.Staff, "GS-1", new[] { new Sale.ProductLine(product, 2) },
            null, null, null, amountReceived: 30m, debtCustomerName: "أحمد", allowDebt: true);

        sale.RefundAll(TestWorld.Admin, "استرجاع", returnToStock: false, shift,
            new Dictionary<Guid, Product> { [product.Id] = product });

        Assert.Equal(0m, shift.ExpectedCash);
        Assert.Equal(30m, sale.Refunds.Single().Amount);
    }

    [Fact]
    public void A_made_drink_is_never_put_back_on_the_shelf_by_a_refund()
    {
        var shift = TestWorld.OpenShift(0m);
        var drink = TestWorld.Sellable("كابتشينو", 30m, stock: 0);
        var sale = Sale.CheckoutCash(shift, TestWorld.Staff, "GS-1",
            new[] { new Sale.ProductLine(drink, 2, RecipeUnitCost: 4.25m, IsMade: true) }, null, null, null);

        sale.RefundAll(TestWorld.Admin, "استرجاع", returnToStock: true, shift,
            new Dictionary<Guid, Product> { [drink.Id] = drink }, new HashSet<Guid> { drink.Id });

        Assert.Equal(0m, drink.StockQuantity);
        Assert.Equal(SaleStatus.Refunded, sale.Status);
    }

    [Fact]
    public void A_refund_is_never_more_than_the_cash_the_drawer_holds()
    {
        var (shift, product, sale) = PaidSale();     // total 40 in the drawer
        shift.RecordCash(CashTransactionType.Expense, CashDirection.Out, 35m, TestWorld.Staff, "rent");
        Assert.Equal(5m, shift.ExpectedCash);

        Assert.Throws<BusinessRuleValidationException>(() =>
            sale.RefundAll(TestWorld.Admin, "استرجاع", returnToStock: true, shift,
                new Dictionary<Guid, Product> { [product.Id] = product }));

        Assert.Equal(SaleStatus.Paid, sale.Status);
        Assert.Empty(sale.Refunds);
    }

    // Moved from KnownDefects (6 Dec 2026): fixed in the domain; every refusal now happens before anything moves.
    [Fact]
    public void Refund_the_drawer_cannot_cover_leaves_stock_and_sale_untouched()
    {
        var shift = TestWorld.OpenShift(0m);
        var cola = TestWorld.Sellable("كولا", 20m, stock: 10);
        var sale = TestWorld.Checkout(shift, (cola, 5m));
        shift.RecordCash(CashTransactionType.Expense, CashDirection.Out, 95m, TestWorld.Staff, "rent");

        Assert.Throws<BusinessRuleValidationException>(() =>
            sale.RefundAll(TestWorld.Admin, "customer changed his mind", returnToStock: true, shift,
                new Dictionary<Guid, Product> { [cola.Id] = cola }));

        // The refund was refused (drawer holds 5, refund is 100) but the five cans are back: a retry restores them twice.
        Assert.Equal(5m, cola.StockQuantity);
        Assert.Equal(SaleStatus.Paid, sale.Status);
    }
}
