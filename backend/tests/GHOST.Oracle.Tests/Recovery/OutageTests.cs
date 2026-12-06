using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Domain.Exceptions;
using GHOST.Oracle;
using GHOST.Oracle.Tests.Support;

namespace GHOST.Oracle.Tests.Recovery;

/// <summary>
/// Power-outage rules, category "Recovery": the outage is never billed, the session closes itself at the last saved
/// moment, the admin's later decision is optional, and the same outage replayed never deducts twice.
/// </summary>
public sealed class OutageTests
{
    [Fact]
    public void The_outage_window_is_deducted_like_any_pause_for_60_random_windows()
    {
        var random = new DeterministicRandom(123123);
        for (var i = 0; i < 60; i++)
        {
            var rate = random.Pick(new[] { 25m, 40m, 60m, 80m });
            var session = new GHOST.Domain.Entities.Session(TestWorld.Staff, Guid.NewGuid(), PlayType.Single, rate);
            var t0 = session.Segments.Single().StartedAt;
            var run = random.Next(60, 400);
            var from = random.Next(1, run - 1);
            var to = from + random.Next(1, 90);
            if (to >= run) to = run - 1;

            session.MarkPowerOutage(t0.AddMinutes(from), t0.AddMinutes(to));
            var billable = SessionBillingRules.Billable(t0, t0.AddMinutes(run), null,
                new[] { new PauseInterval(t0.AddMinutes(from), t0.AddMinutes(to)) });

            Assert.Equal(SessionBillingRules.Total(new[] { new BillingSegment(billable, rate) }),
                session.GetTotalAmount(t0.AddMinutes(run)));
        }
    }

    [Fact]
    public void The_same_outage_replayed_is_recorded_once()
    {
        var session = new GHOST.Domain.Entities.Session(TestWorld.Staff, Guid.NewGuid(), PlayType.Single, 60m);
        var t0 = session.Segments.Single().StartedAt;

        session.MarkPowerOutage(t0.AddMinutes(30), t0.AddMinutes(60));
        session.MarkPowerOutage(t0.AddMinutes(30), t0.AddMinutes(60));

        Assert.Single(session.Segments.Single().Pauses);
        Assert.Equal(150m, session.GetTotalAmount(t0.AddMinutes(180)));   // 3h - 30m at 60/h
    }

    [Fact]
    public void An_outage_that_starts_before_the_segment_bills_nothing_for_that_part()
    {
        var session = new GHOST.Domain.Entities.Session(TestWorld.Staff, Guid.NewGuid(), PlayType.Single, 60m);
        var t0 = session.Segments.Single().StartedAt;
        session.MarkPowerOutage(t0.AddMinutes(-30), t0.AddMinutes(20));

        Assert.Equal(0m, session.GetTotalAmount(t0.AddMinutes(20)));
        Assert.Equal(60m, session.GetTotalAmount(t0.AddMinutes(80)));
    }

    [Fact]
    public void An_outage_needs_a_recovery_time_after_the_last_saved_moment()
    {
        var session = new GHOST.Domain.Entities.Session(TestWorld.Staff, Guid.NewGuid(), PlayType.Single, 40m);
        var t0 = session.StartedAt;
        Assert.Throws<BusinessRuleValidationException>(() => session.MarkPowerOutage(t0.AddMinutes(10), t0.AddMinutes(10)));
        Assert.Throws<BusinessRuleValidationException>(() => session.MarkPowerOutage(t0.AddMinutes(10), t0.AddMinutes(5)));
    }

    [Fact]
    public void The_session_closes_itself_at_the_last_saved_moment_and_the_outage_is_not_billed()
    {
        var session = new GHOST.Domain.Entities.Session(TestWorld.Staff, Guid.NewGuid(), PlayType.Single, 60m);
        var t0 = session.Segments.Single().StartedAt;
        session.MarkPowerOutage(t0.AddMinutes(45), t0.AddMinutes(120));

        session.CloseAfterOutage(TestWorld.Staff);

        Assert.Equal(SessionStatus.Completed, session.Status);
        Assert.False(session.NeedsReview);
        Assert.Equal(45m, session.GetTotalAmount(t0.AddMinutes(300)));
    }

    [Fact]
    public void A_session_that_never_had_an_outage_cannot_be_closed_as_one()
    {
        var session = new GHOST.Domain.Entities.Session(TestWorld.Staff, Guid.NewGuid(), PlayType.Single, 60m);
        Assert.Throws<BusinessRuleValidationException>(() => session.CloseAfterOutage(TestWorld.Staff));
    }

    [Fact]
    public void The_admin_may_set_the_real_end_after_an_outage_but_not_a_future_one()
    {
        var session = new GHOST.Domain.Entities.Session(TestWorld.Staff, Guid.NewGuid(), PlayType.Single, 60m);
        var t0 = session.Segments.Single().StartedAt;
        session.MarkPowerOutage(t0.AddMinutes(40), t0.AddMinutes(60));

        var now = t0.AddMinutes(90);
        Assert.Throws<BusinessRuleValidationException>(() =>
            session.ApproveAfterOutage(TestWorld.Admin, TestWorld.Staff, now.AddMinutes(1), now));
        Assert.Throws<BusinessRuleValidationException>(() =>
            session.ApproveAfterOutage(Guid.Empty, TestWorld.Staff, t0.AddMinutes(50), now));

        session.ApproveAfterOutage(TestWorld.Admin, TestWorld.Staff, t0.AddMinutes(50), now);
        Assert.Equal(SessionStatus.Completed, session.Status);
        Assert.False(session.NeedsReview);
        // The admin ends it at minute 50, but minutes 40-50 were the outage: 40 billed minutes at 60/h.
        Assert.Equal(40m, session.GetTotalAmount(now));
        Assert.Throws<BusinessRuleValidationException>(() =>
            session.ApproveAfterOutage(TestWorld.Admin, TestWorld.Staff, t0.AddMinutes(50), now));
    }

    [Fact]
    public void The_outage_notice_is_acknowledged_once_and_only_after_the_session_closed()
    {
        var session = new GHOST.Domain.Entities.Session(TestWorld.Staff, Guid.NewGuid(), PlayType.Single, 60m);
        var t0 = session.Segments.Single().StartedAt;
        session.MarkPowerOutage(t0.AddMinutes(10), t0.AddMinutes(20));

        Assert.Throws<BusinessRuleValidationException>(() => session.AcknowledgeOutage(TestWorld.Admin, t0.AddMinutes(30)));

        session.CloseAfterOutage(TestWorld.Staff);
        session.AcknowledgeOutage(TestWorld.Admin, t0.AddMinutes(30));
        Assert.Equal(TestWorld.Admin, session.ReviewedById);
        Assert.Throws<BusinessRuleValidationException>(() => session.AcknowledgeOutage(TestWorld.Admin, t0.AddMinutes(31)));
    }

    [Fact]
    public void A_completed_session_is_not_touched_by_a_later_outage_report()
    {
        var session = new GHOST.Domain.Entities.Session(TestWorld.Staff, Guid.NewGuid(), PlayType.Single, 60m);
        session.CompleteSession(TestWorld.Staff);
        var before = session.GetTotalAmount();

        session.MarkPowerOutage(session.StartedAt, session.StartedAt.AddHours(1));

        Assert.False(session.NeedsReview);
        Assert.Equal(before, session.GetTotalAmount());
    }
}
