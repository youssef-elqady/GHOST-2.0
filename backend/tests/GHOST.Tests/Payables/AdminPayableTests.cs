using GHOST.Domain.Entities;
using GHOST.Domain.Exceptions;

namespace GHOST.Tests.Payables;

/// <summary>
/// The rules of what the venue owes the admin for money his own pocket paid (design 3, approved 11 Dec 2026): a payable
/// is a positive amount with a reason, a repayment never takes it past what is left, and every repayment names the cash
/// that carried it.
/// </summary>
public sealed class AdminPayableTests
{
    private static readonly Guid Admin = Guid.NewGuid();
    private static readonly DateTimeOffset Today = new(2026, 12, 11, 10, 0, 0, TimeSpan.FromHours(2));

    private static AdminPayable Payable(decimal amount = 500m) => AdminPayable.Create(amount, "إيجار الشهر", Today, Admin);

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void A_payable_needs_a_positive_amount(decimal amount)
    {
        Assert.Throws<BusinessRuleValidationException>(() => AdminPayable.Create(amount, "إيجار", Today, Admin));
    }

    [Fact]
    public void A_payable_cannot_carry_more_than_two_decimals()
    {
        Assert.Throws<BusinessRuleValidationException>(() => AdminPayable.Create(10.005m, "إيجار", Today, Admin));
    }

    [Fact]
    public void A_payable_needs_a_reason()
    {
        Assert.Throws<BusinessRuleValidationException>(() => AdminPayable.Create(500m, "   ", Today, Admin));
    }

    [Fact]
    public void A_payable_needs_the_person_it_is_owed_to()
    {
        Assert.Throws<BusinessRuleValidationException>(() => AdminPayable.Create(500m, "إيجار", Today, Guid.Empty));
    }

    [Fact]
    public void A_partial_repayment_leaves_the_rest_owed()
    {
        var payable = Payable(500m);

        var settlement = payable.Settle(200m, Guid.NewGuid(), null, Today);

        Assert.Equal(200m, payable.SettledAmount);
        Assert.Equal(300m, payable.Remaining);
        Assert.False(payable.IsSettled);
        Assert.Equal(200m, settlement.Amount);
        Assert.Single(payable.Settlements);
    }

    [Fact]
    public void A_full_repayment_settles_the_payable()
    {
        var payable = Payable(500m);

        payable.Settle(500m, null, Guid.NewGuid(), Today);

        Assert.Equal(0m, payable.Remaining);
        Assert.True(payable.IsSettled);
    }

    [Fact]
    public void A_repayment_above_what_is_left_is_refused()
    {
        var payable = Payable(500m);
        payable.Settle(400m, Guid.NewGuid(), null, Today);

        var error = Assert.Throws<BusinessRuleValidationException>(() => payable.Settle(200m, Guid.NewGuid(), null, Today));

        Assert.Contains("more than what is still owed", error.Message);
        Assert.Equal(400m, payable.SettledAmount);
        Assert.Single(payable.Settlements);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public void A_repayment_must_be_positive(decimal amount)
    {
        var payable = Payable(500m);
        Assert.Throws<BusinessRuleValidationException>(() => payable.Settle(amount, Guid.NewGuid(), null, Today));
    }

    [Fact]
    public void A_repayment_must_name_the_cash_that_carried_it()
    {
        var payable = Payable(500m);

        Assert.Throws<BusinessRuleValidationException>(() => payable.Settle(100m, null, null, Today));
    }

    [Fact]
    public void A_repayment_cannot_point_at_a_drawer_movement_and_a_treasury_draw_at_once()
    {
        var payable = Payable(500m);

        Assert.Throws<BusinessRuleValidationException>(() => payable.Settle(100m, Guid.NewGuid(), Guid.NewGuid(), Today));
    }
}
