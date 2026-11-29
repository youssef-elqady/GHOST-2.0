namespace GHOST.Domain.Common;

/// <summary>
/// The one place business code asks for "now". In every normal run the offset is zero, so this returns exactly
/// <see cref="DateTimeOffset.UtcNow"/>. Only a CI test run can move it (see TestClockGate in the API), which lets a
/// simulation walk through real calendar days. Authentication tokens deliberately keep using the real clock.
/// </summary>
public static class GhostClock
{
    private static long _offsetTicks;

    public static TimeSpan Offset => TimeSpan.FromTicks(Interlocked.Read(ref _offsetTicks));

    public static DateTimeOffset UtcNow
    {
        get
        {
            var ticks = Interlocked.Read(ref _offsetTicks);
            return ticks == 0 ? DateTimeOffset.UtcNow : DateTimeOffset.UtcNow.AddTicks(ticks);
        }
    }

    /// <summary>Moves the clock. Only the guarded test endpoint calls this.</summary>
    public static void SetOffset(TimeSpan offset) => Interlocked.Exchange(ref _offsetTicks, offset.Ticks);
}
