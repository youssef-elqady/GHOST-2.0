using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Domain.Exceptions;
using GHOST.Oracle;
using GHOST.Oracle.Tests.Support;

namespace GHOST.Oracle.Tests.Session;

/// <summary>
/// Session life cycle rules, category "Session": time limits, moving a session, changing the play type, cancelling,
/// and the zero charge of a cancelled session.
/// </summary>
[Collection("GhostClock")]
public sealed class SessionLifecycleTests
{
    private static GHOST.Domain.Entities.Session NewSession(decimal rate = 40m, int? limit = null)
        => new(TestWorld.Staff, Guid.NewGuid(), PlayType.Single, rate, limit);

    [Theory]
    [InlineData(4, false)]
    [InlineData(5, true)]
    [InlineData(30, true)]
    [InlineData(720, true)]
    [InlineData(721, false)]
    public void Time_limit_must_be_between_5_and_720_minutes(int minutes, bool allowed)
    {
        if (allowed)
        {
            var session = NewSession(limit: minutes);
            Assert.Equal(minutes, session.TimeLimitMinutes);
            Assert.True(PolicyRules.TimeLimitValid(minutes));
        }
        else
        {
            Assert.Throws<BusinessRuleValidationException>(() => NewSession(limit: minutes));
            Assert.False(PolicyRules.TimeLimitValid(minutes));
        }
    }

    [Fact]
    public void Extending_the_limit_is_capped_at_1440_minutes_and_by_the_5_to_720_step()
    {
        var session = NewSession(limit: 720);
        session.ExtendTimeLimit(720);
        Assert.Equal(1440, session.TimeLimitMinutes);

        Assert.Throws<BusinessRuleValidationException>(() => session.ExtendTimeLimit(5));   // would pass 1440
        Assert.Throws<BusinessRuleValidationException>(() => session.ExtendTimeLimit(4));   // below the 5-minute step
        Assert.Throws<BusinessRuleValidationException>(() => session.ExtendTimeLimit(721)); // above the 720 step
        Assert.True(PolicyRules.ExtensionValid(720, 720));
        Assert.False(PolicyRules.ExtensionValid(1440, 5));
    }

    [Fact]
    public void An_untimed_session_cannot_be_extended_and_an_open_ended_one_cannot_be_made_open_ended_again()
    {
        var session = NewSession();
        Assert.Throws<BusinessRuleValidationException>(() => session.ExtendTimeLimit(30));
        Assert.Throws<BusinessRuleValidationException>(() => session.MakeOpenEnded());
    }

    [Fact]
    public void The_session_cannot_close_at_its_time_limit_before_the_limit_arrives()
    {
        var session = NewSession(limit: 60);
        Assert.Throws<BusinessRuleValidationException>(() =>
            session.CloseAtTimeLimit(TestWorld.Staff, session.StartedAt.AddMinutes(59)));
    }

    [Fact]
    public void Closing_at_the_time_limit_bills_the_time_actually_used_up_to_it()
    {
        var session = NewSession(rate: 60m, limit: 90);
        var endsAt = session.TimeLimitEndsAt!.Value;
        session.CloseAtTimeLimit(TestWorld.Staff, endsAt.AddMinutes(10));

        Assert.Equal(SessionStatus.Completed, session.Status);
        Assert.Equal(90m, session.GetTotalAmount(endsAt));
        Assert.Equal(SessionBillingRules.Total(new[] { new BillingSegment(TimeSpan.FromMinutes(90), 60m) }), session.GetTotalAmount(endsAt));
    }

    [Fact]
    public void A_session_cannot_move_to_the_device_it_is_already_on()
    {
        var device = Guid.NewGuid();
        var session = new GHOST.Domain.Entities.Session(TestWorld.Staff, device, PlayType.Single, 40m);
        Assert.Throws<BusinessRuleValidationException>(() =>
            session.TransferToDevice(device, PlayType.Single, 40m));
    }

    [Fact]
    public void A_move_starts_a_new_segment_and_each_part_is_billed_at_its_own_rate()
    {
        using var clock = ClockScope.MinutesAgo(60);
        var session = new GHOST.Domain.Entities.Session(TestWorld.Staff, Guid.NewGuid(), PlayType.Single, 40m);
        GHOST.Domain.Common.GhostClock.SetOffset(TimeSpan.FromMinutes(-30));
        session.TransferToDevice(Guid.NewGuid(), PlayType.Multi, 60m);
        GHOST.Domain.Common.GhostClock.SetOffset(TimeSpan.Zero);

        var expected = SessionBillingRules.Total(new[]
        {
            new BillingSegment(TimeSpan.FromMinutes(30), 40m),
            new BillingSegment(TimeSpan.FromMinutes(30), 60m),
        });
        Assert.Equal(expected, session.GetTotalAmount());
        Assert.Equal(2, session.Segments.Count);
    }

    [Fact]
    public void Changing_the_play_type_to_the_same_type_is_refused()
    {
        var session = NewSession();
        Assert.Throws<BusinessRuleValidationException>(() =>
            session.ChangePlayType(PlayType.Single, 40m));
    }

    [Fact]
    public void Changing_the_play_type_while_paused_is_refused_until_the_session_resumes()
    {
        var session = NewSession();
        session.PauseActiveDevice("break");
        Assert.Throws<BusinessRuleValidationException>(() => session.ChangePlayType(PlayType.Movie, 80m));
        session.ResumeActiveDevice();
        session.ChangePlayType(PlayType.Movie, 80m);
        Assert.Equal(2, session.Segments.Count);
    }

    [Fact]
    public void A_cancelled_session_is_never_charged()
    {
        var session = NewSession(rate: 60m);
        session.CancelSession(TestWorld.Staff, "customer changed his mind");
        Assert.Equal(SessionStatus.Cancelled, session.Status);
        Assert.Equal(0m, session.GetTotalAmount(session.StartedAt.AddHours(3)));
    }

    [Fact]
    public void A_cancel_inside_the_window_is_free_and_not_a_void()
    {
        var session = NewSession();
        var now = session.StartedAt.AddMinutes(5);
        session.CancelOrVoid(TestWorld.Staff, SessionCancelReason.ChangedMind, null, PolicyRules.FreeCancelWindow, actorIsAdmin: false, now);

        Assert.Equal(SessionStatus.Cancelled, session.Status);
        Assert.False(session.IsVoided);
        Assert.True(PolicyRules.FreeCancel(now - session.StartedAt, PolicyRules.FreeCancelWindow));
    }

    [Fact]
    public void A_cancel_after_the_window_is_refused_for_staff_and_needs_a_reason_for_an_admin()
    {
        var session = NewSession();
        var late = session.StartedAt.AddMinutes(6);

        Assert.Throws<BusinessRuleValidationException>(() =>
            session.CancelOrVoid(TestWorld.Staff, SessionCancelReason.ChangedMind, null, PolicyRules.FreeCancelWindow, actorIsAdmin: false, late));
        Assert.Throws<BusinessRuleValidationException>(() =>
            session.CancelOrVoid(TestWorld.Admin, SessionCancelReason.ChangedMind, " ", PolicyRules.FreeCancelWindow, actorIsAdmin: true, late));

        session.CancelOrVoid(TestWorld.Admin, SessionCancelReason.Other, "wrong device", PolicyRules.FreeCancelWindow, actorIsAdmin: true, late);
        Assert.True(session.IsVoided);
        Assert.Equal(0m, session.GetTotalAmount(late.AddHours(1)));
    }

    [Fact]
    public void A_session_waiting_for_an_outage_review_accepts_no_other_action()
    {
        var session = NewSession();
        var t0 = session.StartedAt;
        session.MarkPowerOutage(t0.AddMinutes(10), t0.AddMinutes(20));

        Assert.Throws<BusinessRuleValidationException>(() => session.CompleteSession(TestWorld.Staff));
        Assert.Throws<BusinessRuleValidationException>(() => session.PauseActiveDevice());
        Assert.Throws<BusinessRuleValidationException>(() => session.TransferToDevice(Guid.NewGuid(), PlayType.Single, 40m));
    }

    [Fact]
    public void An_ended_session_refuses_every_further_change()
    {
        var session = NewSession();
        session.CompleteSession(TestWorld.Staff);
        Assert.Throws<BusinessRuleValidationException>(() => session.PauseActiveDevice());
        Assert.Throws<BusinessRuleValidationException>(() => session.CompleteSession(TestWorld.Staff));
        Assert.Throws<BusinessRuleValidationException>(() => session.TransferToDevice(Guid.NewGuid(), PlayType.Single, 40m));
    }

    [Fact]
    public void A_session_needs_a_shift_and_a_positive_rate()
    {
        Assert.Throws<BusinessRuleValidationException>(() =>
            new GHOST.Domain.Entities.Session(Guid.Empty, Guid.NewGuid(), PlayType.Single, 40m));
        Assert.Throws<BusinessRuleValidationException>(() =>
            new GHOST.Domain.Entities.Session(TestWorld.Staff, Guid.Empty, PlayType.Single, 40m));
        Assert.Throws<BusinessRuleValidationException>(() =>
            new GHOST.Domain.Entities.Session(TestWorld.Staff, Guid.NewGuid(), PlayType.Single, 0m));
    }
}
