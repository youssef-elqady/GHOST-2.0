using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Domain.Exceptions;
using GHOST.Oracle;
using GHOST.Oracle.Tests.Support;

namespace GHOST.Oracle.Tests.Discount;

/// <summary>
/// Discount rules, category "Discount": the cap is per kind of line (products 10%, play time 50% by default), a percent
/// discount rounds down, a zero total is refused unless the setting allows it, and every discount carries an admin
/// approval and a reason. The oracle returns null for a request that must be refused; the application must throw.
/// </summary>
public sealed class DiscountTests
{
    private static Sale.DiscountInput Input(DiscountType type, decimal value, decimal maxProduct, decimal maxGaming,
        bool allowZero = false, Guid? approver = null, string? reason = "خصم")
        => new(type, value, reason, approver ?? TestWorld.Admin, maxProduct, maxGaming, allowZero);

    [Fact]
    public void Percent_discounts_agree_with_the_oracle_over_400_requests()
    {
        var random = new DeterministicRandom(101010);
        for (var i = 0; i < 400; i++)
        {
            var productSubtotal = random.Next(0, 400);
            var gamingSubtotal = random.Next(0, 400);
            var subtotal = productSubtotal + gamingSubtotal;
            if (subtotal == 0) continue;

            var percent = random.Next(1, 101);
            var maxProduct = random.Pick(new[] { 0m, 10m, 25m, 50m, 100m });
            var maxGaming = random.Pick(new[] { 0m, 10m, 50m, 100m });
            var allowZero = random.NextBool();

            var oracle = DiscountRules.Amount(DiscountKind.Percent, percent, subtotal, productSubtotal, gamingSubtotal,
                maxProduct, maxGaming, allowZero, hasApprover: true, hasReason: true);

            var input = Input(DiscountType.Percent, percent, maxProduct, maxGaming, allowZero);
            if (oracle is null)
                Assert.Throws<BusinessRuleValidationException>(() =>
                    Sale.ComputeDiscountAmount(input, subtotal, productSubtotal, gamingSubtotal));
            else
                Assert.Equal(oracle.Value, Sale.ComputeDiscountAmount(input, subtotal, productSubtotal, gamingSubtotal));
        }
    }

    [Fact]
    public void Fixed_discounts_agree_with_the_oracle_over_200_requests()
    {
        var random = new DeterministicRandom(202020);
        for (var i = 0; i < 200; i++)
        {
            var productSubtotal = random.Next(0, 300);
            var gamingSubtotal = random.Next(0, 300);
            var subtotal = productSubtotal + gamingSubtotal;
            if (subtotal == 0) continue;

            var value = random.Next(1, subtotal + 20);
            var maxProduct = random.Pick(new[] { 0m, 10m, 50m, 100m });
            var maxGaming = random.Pick(new[] { 0m, 50m, 100m });
            var allowZero = random.NextBool();

            var oracle = DiscountRules.Amount(DiscountKind.Fixed, value, subtotal, productSubtotal, gamingSubtotal,
                maxProduct, maxGaming, allowZero, hasApprover: true, hasReason: true);

            var input = Input(DiscountType.Fixed, value, maxProduct, maxGaming, allowZero);
            if (oracle is null)
                Assert.Throws<BusinessRuleValidationException>(() =>
                    Sale.ComputeDiscountAmount(input, subtotal, productSubtotal, gamingSubtotal));
            else
                Assert.Equal(oracle.Value, Sale.ComputeDiscountAmount(input, subtotal, productSubtotal, gamingSubtotal));
        }
    }

    [Fact]
    public void Exactly_at_the_cap_is_allowed_and_one_pound_above_is_refused()
    {
        // 100 of products at the 10% default cap allows exactly 10.
        var allowed = Input(DiscountType.Fixed, 10m, 10m, 50m);
        Assert.Equal(10m, Sale.ComputeDiscountAmount(allowed, 100m, 100m, 0m));

        // The same limit as a percent: 10% of 100 at a 10% cap is exactly the cap and must pass, 15% is over it.
        Assert.Equal(10m, Sale.ComputeDiscountAmount(Input(DiscountType.Percent, 10m, 10m, 0m), 100m, 100m, 0m));
        Assert.Throws<BusinessRuleValidationException>(
            () => Sale.ComputeDiscountAmount(Input(DiscountType.Percent, 15m, 10m, 0m), 100m, 100m, 0m));
        var above = Input(DiscountType.Fixed, 11m, 10m, 50m);
        Assert.Throws<BusinessRuleValidationException>(() => Sale.ComputeDiscountAmount(above, 100m, 100m, 0m));
    }

    [Fact]
    public void The_cap_is_counted_per_kind_of_line()
    {
        // products 100 (10% -> 10) + play time 50 (50% -> 25): at most 35.
        Assert.Equal(35m, DiscountRules.MaxAllowed(100m, 50m, 10m, 50m));
        Assert.Equal(35m, Sale.MaxAllowedDiscount(100m, 50m, 10m, 50m));

        Assert.Equal(30m, Sale.ComputeDiscountAmount(Input(DiscountType.Percent, 20m, 10m, 50m), 150m, 100m, 50m));
        Assert.Throws<BusinessRuleValidationException>(() =>
            Sale.ComputeDiscountAmount(Input(DiscountType.Percent, 25m, 10m, 50m), 150m, 100m, 50m));
    }

    [Fact]
    public void A_percent_discount_rounds_down_so_the_total_stays_whole()
    {
        Assert.Equal(33m, DiscountRules.PercentAmount(101m, 33m));
        Assert.Equal(33m, Sale.ComputeDiscountAmount(Input(DiscountType.Percent, 33m, 100m, 100m), 101m, 101m, 0m));
    }

    [Fact]
    public void A_zero_total_needs_the_admin_setting()
    {
        Assert.Throws<BusinessRuleValidationException>(() =>
            Sale.ComputeDiscountAmount(Input(DiscountType.Fixed, 100m, 100m, 100m, allowZero: false), 100m, 100m, 0m));
        Assert.Equal(100m, Sale.ComputeDiscountAmount(
            Input(DiscountType.Fixed, 100m, 100m, 100m, allowZero: true), 100m, 100m, 0m));
    }

    [Fact]
    public void A_discount_needs_an_approver_a_reason_and_a_positive_value()
    {
        Assert.Throws<BusinessRuleValidationException>(() =>
            Sale.ComputeDiscountAmount(Input(DiscountType.Percent, 10m, 10m, 50m, approver: Guid.Empty), 100m, 100m, 0m));
        Assert.Throws<BusinessRuleValidationException>(() =>
            Sale.ComputeDiscountAmount(Input(DiscountType.Percent, 10m, 10m, 50m, reason: " "), 100m, 100m, 0m));
        Assert.Throws<BusinessRuleValidationException>(() =>
            Sale.ComputeDiscountAmount(Input(DiscountType.Percent, 0m, 10m, 50m), 100m, 100m, 0m));
        Assert.Throws<BusinessRuleValidationException>(() =>
            Sale.ComputeDiscountAmount(Input(DiscountType.Percent, -5m, 10m, 50m), 100m, 100m, 0m));
    }

    [Fact]
    public void A_percent_above_100_and_an_invalid_cap_setting_are_refused()
    {
        Assert.Throws<BusinessRuleValidationException>(() =>
            Sale.ComputeDiscountAmount(Input(DiscountType.Percent, 101m, 100m, 100m, allowZero: true), 100m, 100m, 0m));
        Assert.Throws<BusinessRuleValidationException>(() =>
            Sale.ComputeDiscountAmount(Input(DiscountType.Fixed, 10m, 101m, 50m), 100m, 100m, 0m));
        Assert.Throws<BusinessRuleValidationException>(() =>
            Sale.ComputeDiscountAmount(Input(DiscountType.Fixed, 10m, 10m, -1m), 100m, 100m, 0m));
    }

    [Fact]
    public void A_discount_bigger_than_the_subtotal_is_refused()
    {
        Assert.Throws<BusinessRuleValidationException>(() =>
            Sale.ComputeDiscountAmount(Input(DiscountType.Fixed, 150m, 100m, 100m, allowZero: true), 100m, 100m, 0m));
    }

    [Fact]
    public void A_discount_type_that_is_not_fixed_or_percent_is_refused()
    {
        Assert.Throws<BusinessRuleValidationException>(() =>
            Sale.ComputeDiscountAmount(Input(DiscountType.None, 10m, 10m, 50m), 100m, 100m, 0m));
        Assert.Null(DiscountRules.Amount(DiscountKind.None, 10m, 100m, 100m, 0m, 10m, 50m, false, true, true));
    }

    [Fact]
    public void A_staff_discount_without_the_admin_setting_is_not_a_domain_rule_but_the_cap_still_applies()
    {
        // The handler refuses a staff discount when the setting is off; at the domain level the cap is what protects the money.
        var input = Input(DiscountType.Percent, 15m, DiscountRules.DefaultMaxProductPercent, DiscountRules.DefaultMaxGamingPercent);
        Assert.Throws<BusinessRuleValidationException>(() => Sale.ComputeDiscountAmount(input, 100m, 100m, 0m));
    }
}
