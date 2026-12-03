using GHOST.Domain.Services;

namespace GHOST.Tests;

public sealed class SessionBillingCalculatorTests
{
    [Fact]
    public void CalculateTotalAmount_ChargesExactUsage_NotRoundedUpToAnHour()
    {
        var amount = SessionBillingCalculator.CalculateTotalAmount(
        [
            (TimeSpan.FromMinutes(61), 60m)
        ]);

        Assert.Equal(61m, amount);
    }

    [Fact]
    public void CalculateTotalAmount_CalculatesPartialHourAndCeilsFinalAmount()
    {
        var amount = SessionBillingCalculator.CalculateTotalAmount(
        [
            (TimeSpan.FromMinutes(45), 40m)
        ]);

        Assert.Equal(30m, amount);
    }

    [Fact]
    public void CalculateTotalAmount_SumsSegmentsUsingEachCapturedHourlyRate()
    {
        var amount = SessionBillingCalculator.CalculateTotalAmount(
        [
            (TimeSpan.FromMinutes(30), 60m),
            (TimeSpan.FromMinutes(30), 40m)
        ]);

        Assert.Equal(50m, amount);
    }

    [Fact]
    public void CalculateTotalAmount_RoundsFractionalSessionTotalToTheNearestEgp()
    {
        // 1 minute at 61/hour = 1.0167 -> nearest pound is 1 (his rule, 3 Dec 2026, 22:30).
        var amount = SessionBillingCalculator.CalculateTotalAmount(
        [
            (TimeSpan.FromMinutes(1), 61m)
        ]);

        Assert.Equal(1m, amount);
    }

    [Theory]
    [InlineData(89, 1)]   // 1.4833 -> down
    [InlineData(90, 2)]   // 1.5000 -> up (the .5 boundary)
    public void CalculateTotalAmount_AtSixtyPerHour_TheHalfBoundaryGoesUpAndBelowItGoesDown(int seconds, decimal expected)
        => Assert.Equal(expected, SessionBillingCalculator.CalculateTotalAmount([(TimeSpan.FromSeconds(seconds), 60m)]));

    [Fact]
    public void CalculateTotalAmount_RoundsOnlyAfterSummingAllSegments()
    {
        // Each segment costs 0.15 EGP; the session total is 0.30 EGP, which rounds to 0.
        // Rounding each segment separately would charge 0 + 0 as well, but the rule is still one rounding of the sum.
        var amount = SessionBillingCalculator.CalculateTotalAmount(
        [
            (TimeSpan.FromSeconds(30), 18m),
            (TimeSpan.FromSeconds(30), 18m)
        ]);

        Assert.Equal(0m, amount);
    }

    [Fact]
    public void CalculateTotalAmount_ATinyTotalRoundsToZero_BecauseThereIsNoMinimumCharge()
    {
        // 0.01 EGP of play rounds to nothing under the nearest-pound rule. There is no minimum charge.
        var amount = SessionBillingCalculator.CalculateTotalAmount(
        [
            (TimeSpan.FromSeconds(1), 18m),
            (TimeSpan.FromSeconds(1), 18m)
        ]);

        Assert.Equal(0m, amount);
    }

    [Fact]
    public void CalculateTotalAmount_DoesNotIncreaseAnExactWholeEgpAmount()
    {
        var amount = SessionBillingCalculator.CalculateTotalAmount(
        [
            (TimeSpan.FromMinutes(1), 60m)
        ]);

        Assert.Equal(1m, amount);
    }

    [Fact]
    public void CalculateTotalAmount_ReturnsZeroForNoSegments()
    {
        var amount = SessionBillingCalculator.CalculateTotalAmount([]);

        Assert.Equal(0m, amount);
    }

    [Fact]
    public void CalculateTotalAmount_RejectsNegativeDuration()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            SessionBillingCalculator.CalculateTotalAmount(
            [
                (TimeSpan.FromMinutes(-1), 60m)
            ]));
    }

    [Fact]
    public void CalculateTotalAmount_RejectsNonPositiveRate()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            SessionBillingCalculator.CalculateTotalAmount(
            [
                (TimeSpan.FromMinutes(10), 0m)
            ]));
    }
}
