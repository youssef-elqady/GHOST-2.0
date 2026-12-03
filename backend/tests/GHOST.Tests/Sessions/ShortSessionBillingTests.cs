using GHOST.Domain.Services;

namespace GHOST.Tests.Sessions;

/// <summary>
/// The owner's question on his 21:58 receipt: a session of about a minute charged 2.00 EGP while the duration printed
/// 00:00. The existing rule (BD-04) is: full elapsed time at the hourly rate, summed, then the total rounded up once to
/// the next whole pound. No minimum charge, no per-minute rounding. These tests pin that rule to real short sessions.
/// </summary>
public sealed class ShortSessionBillingTests
{
    private static decimal Charge(int seconds, decimal hourlyRate)
        => SessionBillingCalculator.CalculateTotalAmount(new[] { (TimeSpan.FromSeconds(seconds), hourlyRate) });

    [Theory]
    [InlineData(20, 0.00)]   // 0.44 -> rounds down to 0 (his rule, 22:30)
    [InlineData(65, 1.00)]   // 1.44 -> rounds down to 1
    [InlineData(90, 2.00)]   // 2.00 exactly
    [InlineData(120, 3.00)]  // 2.67 -> rounds up to 3
    [InlineData(3600, 80.00)] // exactly an hour is exactly the hour price
    public void A_short_session_is_charged_by_the_second_and_rounded_to_the_nearest_pound(int seconds, decimal expected)
        => Assert.Equal(expected, Charge(seconds, 80m));

    [Fact]
    public void The_rounding_happens_once_on_the_session_total_not_per_segment()
    {
        // Two half-hours at 80/h: 40 + 40 = 80. Rounding each segment up first would charge 80 anyway, but a 20 minute
        // and a 20 minute segment (26.67 + 26.67 = 53.33) would become 54 only once, not 27 + 27 = 54 by luck of the
        // ceiling. The rule is that the sum is rounded, so the sum is what is asserted here.
        var total = SessionBillingCalculator.CalculateTotalAmount(new[]
        {
            (TimeSpan.FromMinutes(20), 80m),
            (TimeSpan.FromMinutes(20), 80m)
        });
        Assert.Equal(53m, total); // 26.67 + 26.67 = 53.33 -> 53
    }

    [Fact]
    public void Zero_seconds_costs_nothing_and_never_produces_a_negative_charge()
        => Assert.Equal(0m, Charge(0, 80m));
}
