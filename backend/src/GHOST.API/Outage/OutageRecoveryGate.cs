namespace GHOST.API.Outage;

/// <summary>
/// Item 8 (owner, 21 Dec 2026). At start-up two background services can claim the same session: outage recovery closes
/// a session at the last saved moment, and the timed sweep closes it at its chosen time limit. Both load the session,
/// both save it, and whichever saved last won, so the same session could bill differently depending on which one ran
/// first (and the sweep could bill the outage, or recovery could overwrite a close that was already correct).
/// The sweep waits for the recovery pass to finish before its first look, so a session interrupted by a power cut is
/// always settled by the outage rule first. A recovery that never finishes cannot stop the sweep: the wait is bounded
/// by <see cref="Timeout"/>.
/// </summary>
public sealed class OutageRecoveryGate
{
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    private readonly TaskCompletionSource _finished = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Completes once the start-up recovery pass has settled everything it was going to settle.</summary>
    public Task Finished => _finished.Task;

    public void MarkFinished() => _finished.TrySetResult();
}
