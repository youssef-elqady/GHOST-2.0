using GHOST.Domain.Common;
using GHOST.Domain.Enums;
using GHOST.Domain.Exceptions;

namespace GHOST.Domain.Entities;

public sealed class SessionSegment : BaseEntity
{
    private readonly List<SessionPause> _pauses = new();

    public Guid SessionId { get; private set; }
    public Guid DeviceId { get; private set; }
    public PlayType PlayType { get; private set; }
    public decimal AppliedHourlyRate { get; private set; }
    public DateTimeOffset StartedAt { get; private set; }
    public DateTimeOffset? EndedAt { get; private set; }
    public bool IsActive => EndedAt is null;
    public IReadOnlyCollection<SessionPause> Pauses => _pauses.AsReadOnly();

    private SessionSegment()
    {
    }

    internal SessionSegment(Guid sessionId, Guid deviceId, PlayType playType, decimal appliedHourlyRate)
        : this(sessionId, deviceId, playType, appliedHourlyRate, GhostClock.UtcNow)
    {
    }

    /// <summary>
    /// Starts the segment at an explicit instant. The session passes its own start here so the countdown, the bill and
    /// the time limit all read one timestamp: two clock reads a microsecond apart were two references, and at the
    /// half-pound boundary that was two different pounds for the same session (owner, 21 Dec 2026).
    /// </summary>
    internal SessionSegment(Guid sessionId, Guid deviceId, PlayType playType, decimal appliedHourlyRate, DateTimeOffset startedAt)
    {
        if (sessionId == Guid.Empty)
            throw new BusinessRuleValidationException("Session ID cannot be empty.");
        if (deviceId == Guid.Empty)
            throw new BusinessRuleValidationException("Device ID cannot be empty.");
        if (appliedHourlyRate <= 0)
            throw new BusinessRuleValidationException("Applied hourly rate must be greater than zero.");

        SessionId = sessionId;
        DeviceId = deviceId;
        PlayType = playType;
        AppliedHourlyRate = appliedHourlyRate;
        StartedAt = startedAt;
    }

    internal void End()
    {
        if (!IsActive)
            throw new BusinessRuleValidationException("Segment is already ended.");

        // One timestamp for the end and for closing the open pause: two reads left a sliver of a second that was
        // neither played nor paused.
        EndAt(GhostClock.UtcNow);
    }

    internal void Pause(string? reason)
    {
        if (!IsActive)
            throw new BusinessRuleValidationException("Cannot pause an ended segment.");
        if (_pauses.Any(p => p.IsActive))
            throw new BusinessRuleValidationException("Segment is already paused.");

        _pauses.Add(new SessionPause(Id, reason));
        MarkAsUpdated();
    }

    internal bool IsPaused => _pauses.Any(p => p.IsActive);

    /// <summary>Records time the device was not running (power outage) as an already-closed pause, so it is not billed.</summary>
    internal void AddClosedPause(string reason, DateTimeOffset startedAt, DateTimeOffset endedAt)
    {
        var start = startedAt < StartedAt ? StartedAt : startedAt;
        if (endedAt <= start)
            return;

        // The same outage window can be replayed (a crash between the session save and the heartbeat save makes the next
        // start use the same window). Never store the same closed pause twice: it would be deducted from billing twice.
        if (_pauses.Any(p => p.EndedAt == endedAt && p.StartedAt == start && p.Reason == reason))
            return;

        _pauses.Add(new SessionPause(Id, reason, start, endedAt));
        MarkAsUpdated();
    }

    /// <summary>
    /// Ends the segment at an explicit time (admin-approved end after an outage). Pause records are never deleted or
    /// rewritten: billing clips every pause to the segment end, so no pause
    /// ever subtract anything after that end. Every pause is deducted only for its overlap with the segment.
    /// </summary>
    internal void EndAt(DateTimeOffset at)
    {
        if (!IsActive)
            throw new BusinessRuleValidationException("Segment is already ended.");
        if (at < StartedAt)
            throw new BusinessRuleValidationException("The end time cannot be before the session segment started.");

        _pauses.FirstOrDefault(p => p.IsActive)?.EndAt(at);

        EndedAt = at;
        MarkAsUpdated();
    }

    internal void Resume()
    {
        if (!IsActive)
            throw new BusinessRuleValidationException("Cannot resume an ended segment.");

        var activePause = _pauses.FirstOrDefault(p => p.IsActive);
        if (activePause is null)
            throw new BusinessRuleValidationException("Segment is not currently paused.");

        activePause.Resume();
        MarkAsUpdated();
    }

    public TimeSpan GetBillableDuration(DateTimeOffset? calculateUpTo = null)
    {
        var end = calculateUpTo ?? GhostClock.UtcNow;

        // A later segment contributes nothing to a historical calculation
        // performed before that segment began (for example, before a transfer).
        if (end <= StartedAt)
            return TimeSpan.Zero;

        if (EndedAt.HasValue && end > EndedAt.Value)
            end = EndedAt.Value;

        var totalDuration = end - StartedAt;
        var billableDuration = totalDuration - GetDeductedPauseDuration(end);

        return billableDuration.Ticks < 0 ? TimeSpan.Zero : billableDuration;
    }

    /// <summary>
    /// The stretches of this segment the player was really playing, in order: the segment minus the union of its
    /// pauses, clipped to the segment. One source for both the bill and the chosen time limit, so the two can never
    /// disagree about which minutes were played (owner, 21 Dec 2026).
    /// </summary>
    public IReadOnlyList<(DateTimeOffset From, DateTimeOffset To)> GetRunningIntervals(DateTimeOffset upTo)
    {
        var end = upTo;
        if (EndedAt.HasValue && end > EndedAt.Value)
            end = EndedAt.Value;
        if (end <= StartedAt)
            return Array.Empty<(DateTimeOffset From, DateTimeOffset To)>();

        var running = new List<(DateTimeOffset From, DateTimeOffset To)>();
        var cursor = StartedAt;
        foreach (var (from, to) in GetPauseIntervals(end))
        {
            if (from > cursor)
                running.Add((cursor, from));
            if (to > cursor)
                cursor = to;
        }

        if (cursor < end)
            running.Add((cursor, end));

        return running;
    }

    /// <summary>
    /// C1: the union of all pause intervals clipped to [segment start, end]. Overlapping pauses are deducted once.
    /// An active pause counts up to <paramref name="end"/>. Stored pause rows are never changed.
    /// </summary>
    private TimeSpan GetDeductedPauseDuration(DateTimeOffset end)
    {
        var intervals = GetPauseIntervals(end);
        if (intervals.Count == 0)
            return TimeSpan.Zero;

        long ticks = 0;
        foreach (var (from, to) in intervals)
            ticks += (to - from).Ticks;

        return TimeSpan.FromTicks(ticks);
    }

    private List<(DateTimeOffset From, DateTimeOffset To)> GetPauseIntervals(DateTimeOffset end)
    {
        var intervals = new List<(DateTimeOffset From, DateTimeOffset To)>();
        foreach (var pause in _pauses)
        {
            var from = pause.StartedAt < StartedAt ? StartedAt : pause.StartedAt;
            var to = pause.EndedAt ?? end;
            if (to > end)
                to = end;
            if (to > from)
                intervals.Add((from, to));
        }

        if (intervals.Count == 0)
            return intervals;

        intervals.Sort((a, b) => a.From.CompareTo(b.From));

        var merged = new List<(DateTimeOffset From, DateTimeOffset To)>(intervals.Count);
        var curFrom = intervals[0].From;
        var curTo = intervals[0].To;
        for (var i = 1; i < intervals.Count; i++)
        {
            var (f, t) = intervals[i];
            if (f <= curTo)
            {
                if (t > curTo)
                    curTo = t;
            }
            else
            {
                merged.Add((curFrom, curTo));
                curFrom = f;
                curTo = t;
            }
        }

        merged.Add((curFrom, curTo));
        return merged;
    }
}
