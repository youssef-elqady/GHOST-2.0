using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Domain.Exceptions;
using GHOST.Oracle;
using GHOST.Oracle.Tests.Support;

namespace GHOST.Oracle.Tests.ShiftRules;

/// <summary>
/// Drawer and shift rules, category "Shift": expected cash is opening plus every movement, a movement is worth at most
/// two decimals, a repeated idempotency key never moves money twice, and only a shortage needs a written reason.
/// </summary>
public sealed class ShiftDrawerTests
{
    [Fact]
    public void Expected_cash_matches_the_oracle_over_100_random_sequences()
    {
        var random = new DeterministicRandom(313131);
        for (var i = 0; i < 100; i++)
        {
            var opening = random.Next(0, 500);
            var shift = TestWorld.OpenShift(opening);
            var signed = new List<decimal>();
            for (var m = 0; m < random.Next(1, 8); m++)
            {
                var amount = random.Next(1, 100);
                if (random.NextBool())
                {
                    shift.RecordCash(CashTransactionType.Adjustment, CashDirection.In, amount, TestWorld.Admin, "زيادة");
                    signed.Add(amount);
                }
                else
                {
                    // never take out more than the drawer holds
                    if (shift.ExpectedCash - amount < 0) continue;
                    shift.RecordCash(CashTransactionType.Adjustment, CashDirection.Out, amount, TestWorld.Admin, "نقص");
                    signed.Add(-amount);
                }
            }

            Assert.Equal(DrawerRules.ExpectedCash(opening, signed), shift.ExpectedCash);
        }
    }

    [Fact]
    public void The_drawer_never_goes_below_zero()
    {
        var shift = TestWorld.OpenShift(50m);
        Assert.Throws<BusinessRuleValidationException>(() =>
            shift.RecordCash(CashTransactionType.Expense, CashDirection.Out, 60m, TestWorld.Staff, "إيجار"));
        Assert.Equal(50m, shift.ExpectedCash);
    }

    [Fact]
    public void The_same_idempotency_key_never_moves_money_twice()
    {
        var shift = TestWorld.OpenShift(0m);
        var first = shift.RecordCash(CashTransactionType.Adjustment, CashDirection.In, 40m, TestWorld.Admin, "تسوية", idempotencyKey: "k-1");
        var again = shift.RecordCash(CashTransactionType.Adjustment, CashDirection.In, 40m, TestWorld.Admin, "تسوية", idempotencyKey: "k-1");

        Assert.Same(first, again);
        Assert.Single(shift.CashTransactions, t => t.Type == CashTransactionType.Adjustment);
        Assert.Equal(40m, shift.ExpectedCash);

        Assert.Throws<BusinessRuleValidationException>(() =>
            shift.RecordCash(CashTransactionType.Adjustment, CashDirection.In, 41m, TestWorld.Admin, "تسوية", idempotencyKey: "k-1"));
        Assert.Equal(40m, shift.ExpectedCash);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    [InlineData(10.001)]
    public void A_movement_amount_must_be_positive_with_two_decimals(decimal amount)
    {
        var shift = TestWorld.OpenShift(100m);
        Assert.Throws<BusinessRuleValidationException>(() =>
            shift.RecordCash(CashTransactionType.Adjustment, CashDirection.In, amount, TestWorld.Admin, "تسوية"));
        Assert.False(DrawerRules.IsValidMovementAmount(amount));
    }

    [Fact]
    public void A_closed_shift_refuses_new_movements()
    {
        var shift = TestWorld.OpenShift(100m);
        shift.Close(100m, null);
        Assert.Throws<BusinessRuleValidationException>(() =>
            shift.RecordCash(CashTransactionType.SaleCash, CashDirection.In, 10m, TestWorld.Staff));
    }

    [Fact]
    public void The_opening_balance_is_the_first_entry_and_the_opening_cash_cannot_be_negative()
    {
        var shift = TestWorld.OpenShift(250m);
        var opening = shift.CashTransactions.Single();
        Assert.Equal(CashTransactionType.OpeningBalance, opening.Type);
        Assert.Equal(250m, opening.Amount);
        Assert.Throws<BusinessRuleValidationException>(() => TestWorld.OpenShift(-1m));
    }

    [Theory]
    [InlineData(100, 100, CloseOutcome.Matched, false)]
    [InlineData(101, 100, CloseOutcome.Surplus, false)]
    [InlineData(99, 100, CloseOutcome.Shortfall, true)]
    [InlineData(0, 100, CloseOutcome.Shortfall, true)]
    public void Closing_classifies_the_count_against_the_expected_amount(int counted, int expected, CloseOutcome outcome, bool reasonNeeded)
    {
        Assert.Equal(outcome, DrawerRules.Classify(counted, expected));
        Assert.Equal(reasonNeeded, DrawerRules.ReasonRequired(counted, expected));

        var shift = TestWorld.OpenShift(expected);
        if (reasonNeeded)
        {
            Assert.Throws<BusinessRuleValidationException>(() => shift.Close(counted, null));
            shift.Close(counted, "نقص في الدرج");
        }
        else
        {
            shift.Close(counted, null);
        }
        Assert.Equal(outcome == CloseOutcome.Surplus, shift.CashDifference > 0m);
        Assert.Equal((decimal)counted - expected, shift.CashDifference);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(100.001)]
    public void A_close_count_must_be_a_non_negative_amount_with_two_decimals(decimal counted)
    {
        var shift = TestWorld.OpenShift(100m);
        Assert.Throws<BusinessRuleValidationException>(() => shift.Close(counted, "سبب"));
    }

    [Fact]
    public void Handover_money_only_moves_in_its_own_direction()
    {
        var shift = TestWorld.OpenShift(100m);
        shift.RecordCash(CashTransactionType.HandoverOut, CashDirection.Out, 30m, TestWorld.Staff, "تسليم");
        shift.RecordCash(CashTransactionType.HandoverIn, CashDirection.In, 10m, TestWorld.Staff, "استلام");

        Assert.Equal(80m, shift.ExpectedCash);
        Assert.Throws<BusinessRuleValidationException>(() =>
            shift.RecordCash(CashTransactionType.HandoverIn, CashDirection.Out, 5m, TestWorld.Staff, "تسليم"));
        Assert.Throws<BusinessRuleValidationException>(() =>
            shift.RecordCash(CashTransactionType.HandoverOut, CashDirection.In, 5m, TestWorld.Staff, "استلام"));
    }

    [Fact]
    public void A_movement_that_needs_a_reason_refuses_a_blank_one()
    {
        var shift = TestWorld.OpenShift(100m);
        Assert.Throws<BusinessRuleValidationException>(() =>
            shift.RecordCash(CashTransactionType.Expense, CashDirection.Out, 10m, TestWorld.Staff, " "));
        Assert.Throws<BusinessRuleValidationException>(() =>
            shift.RecordCash(CashTransactionType.Refund, CashDirection.Out, 10m, TestWorld.Staff, null));
    }

    [Fact]
    public void One_staff_member_cannot_open_two_shifts_on_the_same_day()
    {
        var day = new BusinessDay(new DateOnly(2026, 12, 6));
        day.OpenShift(TestWorld.Staff, 100m);
        Assert.Throws<BusinessRuleValidationException>(() => day.OpenShift(TestWorld.Staff, 100m));
        day.OpenShift(TestWorld.OtherStaff, 100m);
    }

    [Fact]
    public void A_business_day_cannot_close_with_an_open_shift_and_a_closed_day_takes_no_shift()
    {
        var day = new BusinessDay(new DateOnly(2026, 12, 6));
        var shift = day.OpenShift(TestWorld.Staff, 100m);
        Assert.Throws<BusinessRuleValidationException>(() => day.Close());

        shift.Close(100m, null);
        day.Close();
        Assert.Throws<BusinessRuleValidationException>(() => day.OpenShift(TestWorld.OtherStaff, 50m));
        Assert.Throws<BusinessRuleValidationException>(() => day.Close());
    }
}
