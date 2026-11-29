using GHOST.Domain.Common;

namespace GHOST.API;

/// <summary>TimeProvider that follows <see cref="GhostClock"/>: the real clock unless a CI test run moved it.</summary>
public sealed class GhostTimeProvider : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => GhostClock.UtcNow;
}
