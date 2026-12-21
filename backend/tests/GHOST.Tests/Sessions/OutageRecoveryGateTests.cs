using GHOST.API.Outage;

namespace GHOST.Tests.Sessions;

/// <summary>
/// Item 8 (owner, 21 Dec 2026). At start-up the outage recovery pass and the timed sweep could both close the same
/// session: both load it, both save it, and whichever saved last decided the bill. The sweep now waits on this gate for
/// the recovery pass to finish before its first look, so the outage rule always settles such a session first.
/// </summary>
public sealed class OutageRecoveryGateTests
{
    [Fact]
    public void The_gate_starts_closed_and_opens_once()
    {
        var gate = new OutageRecoveryGate();

        Assert.False(gate.Finished.IsCompleted);

        gate.MarkFinished();
        Assert.True(gate.Finished.IsCompleted);

        // A later recovery pass (a second start-up in the same host) must not throw.
        gate.MarkFinished();
        Assert.True(gate.Finished.IsCompleted);
    }

    [Fact]
    public async Task A_waiter_is_released_when_the_recovery_pass_finishes()
    {
        var gate = new OutageRecoveryGate();
        var waiting = gate.Finished;

        gate.MarkFinished();

        await waiting.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(gate.Finished.IsCompleted);
    }

    [Fact]
    public void The_wait_is_bounded_so_a_broken_recovery_can_never_stop_the_sweep()
    {
        Assert.InRange(OutageRecoveryGate.Timeout, TimeSpan.FromSeconds(1), TimeSpan.FromMinutes(2));
    }
}
