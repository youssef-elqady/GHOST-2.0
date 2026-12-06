using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Domain.Services;
using GHOST.Oracle;
using GHOST.Oracle.Tests.Support;

namespace GHOST.Oracle.Tests.Session;

/// <summary>
/// Session billing, category "Session". The rule (owner, 3 Dec 2026 22:30): seconds at the segment's rate, the raw
/// amounts added, one rounding to the nearest pound at the end. The oracle computes the same rule from the owner's
/// wording; these tests make the application and the oracle agree over hundreds of cases, not three examples.
/// </summary>
public sealed class SessionBillingTests
{
    private static readonly decimal[] Rates = [0.01m, 12.5m, 25m, 40m, 60m, 80m, 90m, 1000m];

    [Fact]
    public void Single_segment_total_matches_the_oracle_for_400_durations_and_rates()
    {
        var random = new DeterministicRandom(20261206);
        for (var i = 0; i < 400; i++)
        {
            var seconds = random.Next(0, 12 * 3600 + 1);
            var rate = random.Pick(Rates);
            var duration = TimeSpan.FromSeconds(seconds);

            var application = SessionBillingCalculator.CalculateTotalAmount(new[] { (duration, rate) });
            var oracle = SessionBillingRules.Total(new[] { new BillingSegment(duration, rate) });

            Assert.Equal(oracle, application);
        }
    }

    [Fact]
    public void Several_segments_are_summed_before_the_one_rounding()
    {
        var random = new DeterministicRandom(777001);
        for (var i = 0; i < 200; i++)
        {
            var count = random.Next(1, 5);
            var segments = new List<(TimeSpan, decimal)>();
            var oracleSegments = new List<BillingSegment>();
            for (var s = 0; s < count; s++)
            {
                var duration = TimeSpan.FromSeconds(random.Next(0, 3 * 3600));
                var rate = random.Pick(Rates);
                segments.Add((duration, rate));
                oracleSegments.Add(new BillingSegment(duration, rate));
            }

            Assert.Equal(SessionBillingRules.Total(oracleSegments), SessionBillingCalculator.CalculateTotalAmount(segments));
        }
    }

    [Theory]
    [InlineData(30, 60, 1)]     // 0.50 EGP: half a pound rounds up
    [InlineData(29, 60, 0)]     // 0.4833: down
    [InlineData(45, 40, 1)]     // 0.50: up
    [InlineData(44, 40, 0)]     // 0.4888: down
    [InlineData(1, 90, 0)]      // 0.025: no minimum charge
    [InlineData(3599, 40, 40)]  // 39.988: up to 40
    [InlineData(3600, 40, 40)]
    [InlineData(1800, 41, 21)]  // 20.5: up
    [InlineData(0, 40, 0)]
    public void Rounding_boundaries_follow_half_away_from_zero(int seconds, int rate, int expected)
    {
        var duration = TimeSpan.FromSeconds(seconds);
        Assert.Equal((decimal)expected, SessionBillingCalculator.CalculateTotalAmount(new[] { (duration, (decimal)rate) }));
        Assert.Equal(SessionBillingRules.Total(new[] { new BillingSegment(duration, rate) }), (decimal)expected);
    }

    [Fact]
    public void A_long_session_never_loses_precision_at_the_hour_mark()
    {
        // 24 hours at 80/h is 1920 exactly, whatever order the segments are given in.
        var whole = SessionBillingCalculator.CalculateTotalAmount(new[] { (TimeSpan.FromHours(24), 80m) });
        var inPieces = SessionBillingCalculator.CalculateTotalAmount(new[]
        {
            (TimeSpan.FromHours(8), 80m), (TimeSpan.FromHours(8), 80m), (TimeSpan.FromHours(8), 80m),
        });
        Assert.Equal(1920m, whole);
        Assert.Equal(whole, inPieces);
    }

    [Fact]
    public void A_rate_of_a_piaster_still_rounds_like_the_rule_says()
    {
        var duration = TimeSpan.FromHours(1);
        Assert.Equal(0m, SessionBillingCalculator.CalculateTotalAmount(new[] { (duration, 0.01m) }));
        Assert.Equal(1m, SessionBillingCalculator.CalculateTotalAmount(new[] { (duration, 0.5m) }));
    }

    [Fact]
    public void Negative_duration_and_non_positive_rate_are_refused()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            SessionBillingCalculator.CalculateTotalAmount(new[] { (TimeSpan.FromSeconds(-1), 40m) }));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            SessionBillingCalculator.CalculateTotalAmount(new[] { (TimeSpan.FromSeconds(60), 0m) }));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            SessionBillingCalculator.CalculateTotalAmount(new[] { (TimeSpan.FromSeconds(60), -40m) }));
    }

    [Fact]
    public void Billable_time_of_a_segment_without_pauses_is_the_wall_time()
    {
        var start = new DateTimeOffset(2026, 12, 6, 18, 0, 0, TimeSpan.FromHours(2));
        var billable = SessionBillingRules.Billable(start, start.AddMinutes(95), null, Array.Empty<PauseInterval>());
        Assert.Equal(TimeSpan.FromMinutes(95), billable);
    }

    [Fact]
    public void Billable_time_never_goes_past_the_segment_end()
    {
        var start = new DateTimeOffset(2026, 12, 6, 18, 0, 0, TimeSpan.FromHours(2));
        var end = start.AddMinutes(30);
        var billable = SessionBillingRules.Billable(start, start.AddHours(5), end, Array.Empty<PauseInterval>());
        Assert.Equal(TimeSpan.FromMinutes(30), billable);
    }

    [Fact]
    public void Billable_time_before_the_segment_started_is_zero()
    {
        var start = new DateTimeOffset(2026, 12, 6, 18, 0, 0, TimeSpan.FromHours(2));
        Assert.Equal(TimeSpan.Zero, SessionBillingRules.Billable(start, start.AddMinutes(-10), null, Array.Empty<PauseInterval>()));
    }

    [Fact]
    public void Overlapping_pauses_are_deducted_once_in_the_oracle_too()
    {
        var start = new DateTimeOffset(2026, 12, 6, 18, 0, 0, TimeSpan.FromHours(2));
        var pauses = new[]
        {
            new PauseInterval(start.AddMinutes(10), start.AddMinutes(40)),
            new PauseInterval(start.AddMinutes(30), start.AddMinutes(60)),
        };
        Assert.Equal(TimeSpan.FromMinutes(50), SessionBillingRules.UnionLength(start, start.AddMinutes(120), pauses));
    }

    [Fact]
    public void A_session_that_ran_with_pauses_bills_exactly_what_the_oracle_says()
    {
        var random = new DeterministicRandom(5150);
        for (var i = 0; i < 120; i++)
        {
            var rate = random.Pick(new[] { 25m, 40m, 60m, 80m });
            var session = new GHOST.Domain.Entities.Session(TestWorld.Staff, Guid.NewGuid(), PlayType.Single, rate);
            var t0 = session.Segments.Single().StartedAt;
            var runMinutes = random.Next(30, 600);

            var pauses = new List<PauseInterval>();
            var pauseCount = random.Next(0, 4);
            var cursor = 0;
            for (var p = 0; p < pauseCount; p++)
            {
                cursor += random.Next(5, 90);
                var from = cursor;
                var to = from + random.Next(1, 60);
                if (from >= runMinutes) break;
                session.MarkPowerOutage(t0.AddMinutes(from), t0.AddMinutes(to));
                pauses.Add(new PauseInterval(t0.AddMinutes(from), t0.AddMinutes(to)));
                cursor = to;
            }

            var billable = SessionBillingRules.Billable(t0, t0.AddMinutes(runMinutes), null, pauses);
            var expected = SessionBillingRules.Total(new[] { new BillingSegment(billable, rate) });

            Assert.Equal(expected, session.GetTotalAmount(t0.AddMinutes(runMinutes)));
            Assert.Equal(billable, session.GetTotalBillableDuration(t0.AddMinutes(runMinutes)));
        }
    }
}
