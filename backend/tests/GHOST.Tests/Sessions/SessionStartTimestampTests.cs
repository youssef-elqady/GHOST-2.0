using GHOST.Domain.Entities;
using GHOST.Domain.Enums;

namespace GHOST.Tests.Sessions;

/// <summary>
/// Item 8 (owner, 21 Dec 2026): one single start instant is the reference for the countdown, the bill and the time
/// limit. Two clock reads gave two references a microsecond apart, so the same session at the same rate could produce
/// two different pounds at the half-pound boundary. A 45-minute limit at 30 EGP an hour is 22.50, and the rule rounds
/// that up to 23, always.
/// </summary>
public sealed class SessionStartTimestampTests
{
    private static Session NewSession(int? limit, decimal rate) =>
        new(Guid.NewGuid(), Guid.NewGuid(), PlayType.Single, rate, limit);

    [Fact]
    public void The_session_and_its_first_segment_start_at_the_same_instant()
    {
        var session = NewSession(45, 30m);

        Assert.Equal(session.CreatedAt, session.StartedAt);
        Assert.Equal(session.StartedAt, session.Segments.Single().StartedAt);
    }

    [Fact]
    public void A_45_minute_limit_at_30_an_hour_bills_23_and_never_22()
    {
        var session = NewSession(45, 30m);
        var endsAt = session.TimeLimitEndsAt!.Value;

        // The limit is measured from the same instant the bill starts from.
        Assert.Equal(TimeSpan.FromMinutes(45), endsAt - session.Segments.Single().StartedAt);

        // 45 minutes at 30 EGP/h is 22.50, which the owner's rule rounds up to 23. It must not become 22 because the
        // segment started a tick after the session did.
        Assert.Equal(23m, session.GetTotalAmount(endsAt));
    }

    [Fact]
    public void The_counter_the_bill_and_the_limit_all_read_the_same_instant()
    {
        var session = NewSession(45, 30m);
        var start = session.Segments.Single().StartedAt;
        var endsAt = session.TimeLimitEndsAt!.Value;

        Assert.Equal(start.AddMinutes(45), endsAt);

        // Closing at the limit bills exactly the limit, and nothing after it.
        session.CloseAtTimeLimit(Guid.NewGuid(), endsAt);
        Assert.Equal(endsAt, session.Segments.Single().EndedAt);
        Assert.Equal(TimeSpan.FromMinutes(45), session.GetTotalBillableDuration(endsAt.AddHours(2)));
        Assert.Equal(23m, session.GetTotalAmount(endsAt.AddHours(2)));
    }

    [Fact]
    public void A_move_to_another_device_leaves_no_gap_and_no_double_counting()
    {
        var session = NewSession(null, 60m);

        session.TransferToDevice(Guid.NewGuid(), PlayType.Single, 60m);

        var segments = session.Segments.OrderBy(segment => segment.StartedAt).ToList();
        Assert.Equal(2, segments.Count);
        Assert.Equal(segments[0].EndedAt, segments[1].StartedAt);
    }
}
