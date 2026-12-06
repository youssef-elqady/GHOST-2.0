using GHOST.Domain.Common;

namespace GHOST.Oracle.Tests.Support;

/// <summary>
/// Moves the domain clock for one test and puts it back afterwards. Only the tests that need a session to have really
/// happened in the past use it; they all live in the "GhostClock" collection, which xUnit runs on its own so no other
/// test sees a moved clock.
/// </summary>
internal sealed class ClockScope : IDisposable
{
    private readonly TimeSpan _previous;

    private ClockScope(TimeSpan offset)
    {
        _previous = GhostClock.Offset;
        GhostClock.SetOffset(offset);
    }

    public static ClockScope At(TimeSpan offset) => new(offset);

    public static ClockScope MinutesAgo(int minutes) => new(TimeSpan.FromMinutes(-minutes));

    public void Dispose() => GhostClock.SetOffset(_previous);
}

[CollectionDefinition("GhostClock", DisableParallelization = true)]
public sealed class GhostClockCollection
{
}
