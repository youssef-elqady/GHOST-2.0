using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Domain.Exceptions;

namespace GHOST.Tests.Sessions;

/// <summary>
/// A session with a chosen time limit. Billing is untouched: it still happens at the end and any
/// extra time simply bills at the room's normal rate. The limit only drives the countdown staff see.
/// </summary>
public sealed class TimedSessionTests
{
    private static Session NewSession(int? limit) =>
        new(Guid.NewGuid(), Guid.NewGuid(), PlayType.Single, 60m, limit);

    [Fact]
    public void Start_WithLimit_StoresIt_Untimed_StaysNull()
    {
        Assert.Equal(120, NewSession(120).TimeLimitMinutes);
        Assert.Null(NewSession(null).TimeLimitMinutes);
    }

    [Fact]
    public void Start_RejectsLimitsOutsideFiveTo720Minutes()
    {
        Assert.Throws<BusinessRuleValidationException>(() => NewSession(0));
        Assert.Throws<BusinessRuleValidationException>(() => NewSession(4));
        Assert.Throws<BusinessRuleValidationException>(() => NewSession(721));
        Assert.Throws<BusinessRuleValidationException>(() => NewSession(-30));
    }

    [Fact]
    public void BillableTime_GrowsBelow_AndBeyondTheLimit_NothingStopsBilling()
    {
        var session = NewSession(60);
        var later = DateTimeOffset.UtcNow.AddMinutes(75);

        var billable = session.GetTotalBillableDuration(later);

        Assert.True(billable.TotalMinutes >= 74, $"expected >=74 billable minutes, got {billable.TotalMinutes}");
        Assert.Equal(SessionStatus.Active, session.Status); // never auto-closed
    }

    [Fact]
    public void Extend_AddsMinutes_AndKeepsTheSessionRunning()
    {
        var session = NewSession(60);
        session.ExtendTimeLimit(30);
        Assert.Equal(90, session.TimeLimitMinutes);
        Assert.Equal(SessionStatus.Active, session.Status);
    }

    [Fact]
    public void Extend_RequiresAnExistingLimit_AndSaneExtra()
    {
        Assert.Throws<BusinessRuleValidationException>(() => NewSession(null).ExtendTimeLimit(30));
        Assert.Throws<BusinessRuleValidationException>(() => NewSession(60).ExtendTimeLimit(0));
        Assert.Throws<BusinessRuleValidationException>(() => NewSession(60).ExtendTimeLimit(721));
        Assert.Throws<BusinessRuleValidationException>(() => NewSession(720).ExtendTimeLimit(721)); // 1441 total
    }

    [Fact]
    public void MakeOpenEnded_ClearsTheLimit_AndIsIdempotentOnlyOnce()
    {
        var session = NewSession(60);
        session.MakeOpenEnded();
        Assert.Null(session.TimeLimitMinutes);
        Assert.Throws<BusinessRuleValidationException>(() => session.MakeOpenEnded());
    }

    [Fact]
    public void TimeLimitChanges_RejectEndedSessions()
    {
        var session = NewSession(60);
        session.CompleteSession(Guid.NewGuid());
        Assert.Throws<BusinessRuleValidationException>(() => session.ExtendTimeLimit(30));
        Assert.Throws<BusinessRuleValidationException>(() => session.MakeOpenEnded());
    }
}
