namespace GHOST.Oracle;

/// <summary>One stretch of billable play at one hourly rate (a session segment).</summary>
public readonly record struct BillingSegment(TimeSpan BillableDuration, decimal HourlyRate);

/// <summary>One pause window inside a segment; a null end means the pause is still running.</summary>
public readonly record struct PauseInterval(DateTimeOffset From, DateTimeOffset? To);

/// <summary>
/// Session billing (owner's rule, 3 Dec 2026 22:30): play time is billed by the second at the hourly rate in force
/// for each segment, the unrounded segment amounts are added first, and the session total is rounded once to the
/// nearest whole pound, half away from zero. There is no minimum charge: a very short play can round to zero.
/// Pauses are never billed, and overlapping pauses are deducted once (their union), clipped to the segment.
/// </summary>
public static class SessionBillingRules
{
    public const decimal SecondsPerHour = 3600m;

    /// <summary>The charge of one segment before any rounding.</summary>
    public static decimal RawAmount(TimeSpan billableDuration, decimal hourlyRate)
    {
        if (billableDuration < TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(billableDuration), "Billable duration cannot be negative.");
        if (hourlyRate <= 0m)
            throw new ArgumentOutOfRangeException(nameof(hourlyRate), "Hourly rate must be above zero.");

        var seconds = billableDuration.Ticks / (decimal)TimeSpan.TicksPerSecond;
        return seconds * hourlyRate / SecondsPerHour;
    }

    /// <summary>The session total: sum of the raw segment amounts, rounded once at the end.</summary>
    public static decimal Total(IEnumerable<BillingSegment> segments)
    {
        ArgumentNullException.ThrowIfNull(segments);
        var raw = 0m;
        foreach (var segment in segments)
            raw += RawAmount(segment.BillableDuration, segment.HourlyRate);
        return Money.RoundEgp(raw);
    }

    /// <summary>
    /// The billable time of one segment: wall time from the segment start to the calculation time (or to the
    /// segment end, whichever is earlier), minus the union of the pauses clipped to that window. Never negative.
    /// </summary>
    public static TimeSpan Billable(
        DateTimeOffset segmentStart,
        DateTimeOffset calculationTime,
        DateTimeOffset? segmentEnd,
        IEnumerable<PauseInterval> pauses)
    {
        var end = calculationTime;
        if (segmentEnd is { } ended && ended < end)
            end = ended;
        if (end <= segmentStart)
            return TimeSpan.Zero;

        var wall = end - segmentStart;
        var deducted = UnionLength(segmentStart, end, pauses);
        var billable = wall - deducted;
        return billable < TimeSpan.Zero ? TimeSpan.Zero : billable;
    }

    /// <summary>Length of the union of the pause windows, each clipped to [start, end].</summary>
    public static TimeSpan UnionLength(DateTimeOffset start, DateTimeOffset end, IEnumerable<PauseInterval> pauses)
    {
        var windows = new List<(DateTimeOffset From, DateTimeOffset To)>();
        foreach (var pause in pauses)
        {
            var from = pause.From < start ? start : pause.From;
            var to = pause.To ?? end;
            if (to > end) to = end;
            if (to > from) windows.Add((from, to));
        }

        windows.Sort((a, b) => a.From.CompareTo(b.From));
        long ticks = 0;
        var index = 0;
        while (index < windows.Count)
        {
            var currentFrom = windows[index].From;
            var currentTo = windows[index].To;
            index++;
            while (index < windows.Count && windows[index].From <= currentTo)
            {
                if (windows[index].To > currentTo) currentTo = windows[index].To;
                index++;
            }
            ticks += (currentTo - currentFrom).Ticks;
        }
        return TimeSpan.FromTicks(ticks);
    }
}
