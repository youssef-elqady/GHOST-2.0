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
}
