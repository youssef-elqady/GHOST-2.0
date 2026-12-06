using GHOST.Domain.Entities;
using GHOST.Domain.Enums;

namespace GHOST.Tests.Devices;

/// <summary>
/// A special hourly rate is a discount on the shelf rate. When a later rate cut leaves it above the normal rate, a
/// special session bills the normal rate: the special customer must never be charged more than everyone else.
/// </summary>
public sealed class StaleSpecialRateTests
{
    [Fact]
    public void A_special_rate_below_the_normal_rate_is_the_rate_billed()
    {
        var device = new Device("PS5 1", "PS5");
        device.SetRate(PlayType.Single, 25m);
        device.Rates.Single(r => r.PlayType == PlayType.Single).SetSpecialHourlyRate(15m);

        Assert.Equal(15m, device.GetSpecialOrNormalRate(PlayType.Single));
    }

    [Fact]
    public void A_special_rate_left_above_the_normal_rate_bills_the_normal_rate()
    {
        var device = new Device("PS5 1", "PS5");
        device.SetRate(PlayType.Single, 25m);
        device.Rates.Single(r => r.PlayType == PlayType.Single).SetSpecialHourlyRate(15m);
        device.SetRate(PlayType.Single, 10m);

        Assert.Equal(10m, device.GetSpecialOrNormalRate(PlayType.Single));
    }

    [Fact]
    public void A_movie_bills_the_single_special_rate_plus_the_movie_extra_when_that_is_below_the_movie_rate()
    {
        var device = new Device("PS5 1", "PS5");
        device.SetRate(PlayType.Single, 25m);
        device.SetRate(PlayType.Movie, 45m);
        device.Rates.Single(r => r.PlayType == PlayType.Single).SetSpecialHourlyRate(15m);

        // 15 + 20 (the owner-approved movie extra) is below the 45 movie rate, so it is the special rate that bills.
        Assert.Equal(35m, device.GetSpecialOrNormalRate(PlayType.Movie));
    }
}
