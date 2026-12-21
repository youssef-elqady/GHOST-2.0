using GHOST.Domain.Entities;
using GHOST.Domain.Enums;

namespace GHOST.Tests.Sessions;

/// <summary>
/// Item 8 (owner, 21 Dec 2026). A power cut closes a session at the last saved moment, and the chosen time limit still
/// caps it: if the limit had already run out before the cut, the session ends at the limit, exactly where the timed
/// sweep would have ended it. Otherwise the same session would bill differently depending on which path won.
/// </summary>
public sealed class OutageCloseAtLimitTests
{
    private static Session NewSession(int? limit, decimal rate = 60m) =>
        new(Guid.NewGuid(), Guid.NewGuid(), PlayType.Single, rate, limit);

    [Fact]
    public void A_power_cut_after_the_chosen_time_closes_the_session_at_its_limit()
    {
        var session = NewSession(45);
        var start = session.StartedAt;

        // Played 50 minutes, then the PC died: the customer's 45 minutes were already used up.
        session.MarkPowerOutage(start.AddMinutes(50), start.AddMinutes(70));
        session.CloseAfterOutage(Guid.NewGuid());

        Assert.Equal(SessionStatus.Completed, session.Status);
        Assert.Equal(start.AddMinutes(45), session.Segments.Single().EndedAt);
        Assert.Equal(TimeSpan.FromMinutes(45), session.GetTotalBillableDuration(start.AddHours(3)));
        Assert.Equal(45m, session.GetTotalAmount(start.AddHours(3)));
    }

    [Fact]
    public void A_power_cut_before_the_chosen_time_still_closes_at_the_last_saved_moment()
    {
        var session = NewSession(45);
        var start = session.StartedAt;

        session.MarkPowerOutage(start.AddMinutes(20), start.AddMinutes(70));
        session.CloseAfterOutage(Guid.NewGuid());

        Assert.Equal(start.AddMinutes(20), session.Segments.Single().EndedAt);
        Assert.Equal(20m, session.GetTotalAmount(start.AddHours(3)));
    }

    [Fact]
    public void A_power_cut_on_an_untimed_session_is_unchanged()
    {
        var session = NewSession(null);
        var start = session.StartedAt;

        session.MarkPowerOutage(start.AddMinutes(20), start.AddMinutes(70));
        session.CloseAfterOutage(Guid.NewGuid());

        Assert.Equal(start.AddMinutes(20), session.Segments.Single().EndedAt);
    }
}
