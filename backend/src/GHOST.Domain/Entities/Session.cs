using GHOST.Domain.Common;
using GHOST.Domain.Enums;
using GHOST.Domain.Exceptions;
using GHOST.Domain.Services;

namespace GHOST.Domain.Entities;

public sealed class Session : BaseEntity
{
    private readonly List<SessionSegment> _segments = new();

    public Guid StartShiftId { get; private set; }

    public Guid? EndShiftId { get; private set; }

    public SessionStatus Status { get; private set; }

    public string? CancellationReason { get; private set; }

    public DateTimeOffset? CancelledAt { get; private set; }

    /// <summary>True when an Admin cancelled the session after the free cancellation window.</summary>
    public bool IsVoided { get; private set; }

    public const string PowerOutageReason = "Power outage";

    /// <summary>Set when the system was down while this session ran. Billing is frozen until an Admin approves an end time.</summary>
    public bool NeedsReview { get; private set; }

    public DateTimeOffset? OutageStartedAt { get; private set; }

    public DateTimeOffset? OutageEndedAt { get; private set; }

    public Guid? ReviewedById { get; private set; }

    public DateTimeOffset? ReviewedAt { get; private set; }

    public DateTimeOffset StartedAt => CreatedAt;

    /// <summary>True when the session started at the special hourly rate. Decided once at start and never changed afterwards.</summary>
    /// <summary>Chosen time limit in minutes. Null means untimed. Billing is unchanged: extra time bills at the normal rate.</summary>
    public int? TimeLimitMinutes { get; private set; }

    public bool UsesSpecialPrice { get; private set; }

    /// <summary>The person the special rate was given to. Required when UsesSpecialPrice.</summary>
    public Guid? SpecialCustomerId { get; private set; }

    /// <summary>Only valid on a session that has just been created, before it is saved.</summary>
    public void MarkSpecialAtStart(Guid customerId)
    {
        if (customerId == Guid.Empty)
            throw new BusinessRuleValidationException("A special rate needs the beneficiary's name.");
        if (_segments.Count != 1 || UsesSpecialPrice)
            throw new BusinessRuleValidationException("The special rate can only be set when the session starts.");
        UsesSpecialPrice = true;
        SpecialCustomerId = customerId;
    }

    public IReadOnlyCollection<SessionSegment> Segments => _segments.AsReadOnly();

    private Session()
    {
    }

    public Session(
        Guid startShiftId,
        Guid initialDeviceId,
        PlayType playType,
        decimal appliedHourlyRate,
        int? timeLimitMinutes = null)
    {
        if (startShiftId == Guid.Empty)
            throw new BusinessRuleValidationException("StartShiftId cannot be empty.");

        if (timeLimitMinutes is < 5 or > 720)
            throw new BusinessRuleValidationException("The time limit must be between 5 and 720 minutes.");

        StartShiftId = startShiftId;
        Status = SessionStatus.Active;
        TimeLimitMinutes = timeLimitMinutes;

        // The session's own start is the one reference for the countdown, the bill and the time limit: the first
        // segment starts at exactly that instant, not at a second clock read a microsecond later.
        var firstSegment = new SessionSegment(Id, initialDeviceId, playType, appliedHourlyRate, StartedAt);
        _segments.Add(firstSegment);
    }

    public SessionSegment? GetActiveSegment()
    {
        return _segments.FirstOrDefault(s => s.IsActive);
    }

    public void TransferToDevice(Guid newDeviceId, PlayType playType, decimal appliedHourlyRate, DateTimeOffset? now = null)
    {
        EnsureSessionIsActive();
        EnsurePaidTimeNotExceeded(now);

        var activeSegment = GetActiveSegment();
        if (activeSegment is null)
            throw new BusinessRuleValidationException("No active segment to transfer from.");

        if (activeSegment.DeviceId == newDeviceId)
            throw new BusinessRuleValidationException("Cannot transfer to the same device.");

        activeSegment.End();

        // The new segment starts at the instant the old one ended: no gap between them, and no second clock read.
        var newSegment = new SessionSegment(Id, newDeviceId, playType, appliedHourlyRate, activeSegment.EndedAt!.Value);
        _segments.Add(newSegment);

        MarkAsUpdated();
    }

    /// <summary>The player stays longer: the limit grows by a fixed extra duration. Extra time bills at the normal rate already on the session; nothing else changes.</summary>
    public void ExtendTimeLimit(int extraMinutes)
    {
        EnsureSessionIsActive();
        if (TimeLimitMinutes is null)
            throw new BusinessRuleValidationException("This session has no time limit to extend.");
        if (extraMinutes is < 5 or > 720)
            throw new BusinessRuleValidationException("The extra time must be between 5 and 720 minutes.");
        if (TimeLimitMinutes.Value + extraMinutes > 1440)
            throw new BusinessRuleValidationException("The total time limit cannot exceed 1440 minutes.");

        TimeLimitMinutes += extraMinutes;
        MarkAsUpdated();
    }

    /// <summary>
    /// The moment the chosen time limit is used up.
    /// The limit counts the player's play time, so a pause extends it by exactly the paused duration: a 45-minute
    /// session with 10 minutes of pause gives 45 minutes of play and ends after 55 real minutes (owner, 21 Dec 2026).
    /// Once the limit is used up this is the exact instant it ran out. While play time is left it is the moment the
    /// limit would run out if the session kept playing from <paramref name="now"/> (while paused, that is the staff
    /// countdown holding still).
    /// </summary>
    public DateTimeOffset? GetTimeLimitEndsAt(DateTimeOffset now)
    {
        if (TimeLimitMinutes is not { } minutes)
            return null;

        var remaining = TimeSpan.FromMinutes(minutes);
        foreach (var segment in _segments.OrderBy(s => s.StartedAt))
        {
            foreach (var (from, to) in segment.GetRunningIntervals(now))
            {
                var length = to - from;
                if (remaining <= length)
                    return from + remaining;
                remaining -= length;
            }
        }

        return now + remaining;
    }

    /// <summary>The moment the chosen time limit is used up, read at this instant.</summary>
    public DateTimeOffset? TimeLimitEndsAt => GetTimeLimitEndsAt(GhostClock.UtcNow);

    /// <summary>
    /// The chosen time ran out and nobody extended it: the session closes at that exact moment and bills the time
    /// actually used up to it. The amount is the same figure a staff member would get ending it by hand at that second.
    /// </summary>
    public void CloseAtTimeLimit(Guid endShiftId, DateTimeOffset now)
    {
        EnsureSessionIsActive();

        if (endShiftId == Guid.Empty)
            throw new BusinessRuleValidationException("EndShiftId cannot be empty when completing a session.");

        if (GetTimeLimitEndsAt(now) is not { } endsAt)
            throw new BusinessRuleValidationException("This session has no time limit.");

        if (now < endsAt)
            throw new BusinessRuleValidationException("The session's time limit has not run out yet.");

        var activeSegment = GetActiveSegment()
            ?? throw new BusinessRuleValidationException("No active segment to end.");

        activeSegment.EndAt(endsAt);
        Status = SessionStatus.Completed;
        EndShiftId = endShiftId;
        MarkAsUpdated();
    }

    /// <summary>The player stays with no fixed end: the limit is cleared and the session runs open-ended.</summary>
    public void MakeOpenEnded()
    {
        EnsureSessionIsActive();
        if (TimeLimitMinutes is null)
            throw new BusinessRuleValidationException("This session is already open-ended.");

        TimeLimitMinutes = null;
        MarkAsUpdated();
    }

    /// <summary>Play to movie or back on the same device: the running segment ends and a new one starts at the new rate, so each part is billed at its own rate.</summary>
    public void ChangePlayType(PlayType playType, decimal appliedHourlyRate, DateTimeOffset? now = null)
    {
        EnsureSessionIsActive();
        EnsurePaidTimeNotExceeded(now);

        var activeSegment = GetActiveSegment();
        if (activeSegment is null)
            throw new BusinessRuleValidationException("No active segment to change.");
        if (activeSegment.PlayType == playType)
            throw new BusinessRuleValidationException("The session already uses this play type.");
        if (activeSegment.Pauses.Any(p => p.IsActive))
            throw new BusinessRuleValidationException("Resume the session before changing its play type.");

        var deviceId = activeSegment.DeviceId;
        activeSegment.End();
        _segments.Add(new SessionSegment(Id, deviceId, playType, appliedHourlyRate, activeSegment.EndedAt!.Value));
        MarkAsUpdated();
    }

    public void PauseActiveDevice(string? reason = null)
    {
        EnsureSessionIsActive();

        var activeSegment = GetActiveSegment();
        if (activeSegment is null)
            throw new BusinessRuleValidationException("No active segment to pause.");

        activeSegment.Pause(reason);
        MarkAsUpdated();
    }

    public void ResumeActiveDevice()
    {
        EnsureSessionIsActive();

        var activeSegment = GetActiveSegment();
        if (activeSegment is null)
            throw new BusinessRuleValidationException("No active segment to resume.");

        activeSegment.Resume();
        MarkAsUpdated();
    }

    public void CompleteSession(Guid endShiftId)
    {
        EnsureSessionIsActive();

        if (endShiftId == Guid.Empty)
            throw new BusinessRuleValidationException("EndShiftId cannot be empty when completing a session.");

        var activeSegment = GetActiveSegment();
        activeSegment?.End();

        Status = SessionStatus.Completed;
        EndShiftId = endShiftId;
        MarkAsUpdated();
    }

    public void CancelSession(Guid endShiftId, string reason)
    {
        EnsureSessionIsActive();

        if (endShiftId == Guid.Empty)
            throw new BusinessRuleValidationException("EndShiftId cannot be empty when cancelling a session.");

        if (string.IsNullOrWhiteSpace(reason))
            throw new BusinessRuleValidationException("Cancellation reason is required.");

        var activeSegment = GetActiveSegment();
        activeSegment?.End();

        Status = SessionStatus.Cancelled;
        EndShiftId = endShiftId;
        CancellationReason = reason.Trim();
        CancelledAt = GhostClock.UtcNow;
        MarkAsUpdated();
    }

    /// <summary>
    /// Cancels (inside the window, any operator) or voids (after the window, Admin only)
    /// a session according to SRS BD-03. The charge becomes zero; time is kept for analytics.
    /// </summary>
    public void CancelOrVoid(
        Guid endShiftId,
        SessionCancelReason reason,
        string? details,
        TimeSpan cancelWindow,
        bool actorIsAdmin,
        DateTimeOffset? now = null)
    {
        EnsureSessionIsActive();

        if (!Enum.IsDefined(reason))
            throw new BusinessRuleValidationException("Cancellation reason is invalid.");

        if (cancelWindow < TimeSpan.Zero)
            throw new BusinessRuleValidationException("Cancel window cannot be negative.");

        var at = now ?? GhostClock.UtcNow;
        var withinWindow = at - StartedAt <= cancelWindow;
        var text = details?.Trim();

        if (!withinWindow && !actorIsAdmin)
            throw new BusinessRuleValidationException(
                "The cancellation window has passed. End the session and charge the played time, or ask an admin to void it.");

        if ((reason == SessionCancelReason.Other || !withinWindow) && string.IsNullOrWhiteSpace(text))
            throw new BusinessRuleValidationException(
                withinWindow
                    ? "Details are required when the reason is Other."
                    : "A written reason is required to void a session.");

        CancelSession(
            endShiftId,
            string.IsNullOrEmpty(text) ? reason.ToString() : $"{reason}: {text}");
        IsVoided = !withinWindow;
    }

    public TimeSpan GetTotalBillableDuration(DateTimeOffset? calculateUpTo = null)
    {
        var calculationTime = calculateUpTo ?? GhostClock.UtcNow;
        var totalTicks = _segments.Sum(s => s.GetBillableDuration(calculationTime).Ticks);
        return TimeSpan.FromTicks(totalTicks);
    }

    public decimal GetTotalAmount(DateTimeOffset? calculateUpTo = null)
    {
        // A cancelled or voided session is never charged (BD-03, ERD 6.3.1).
        if (Status == SessionStatus.Cancelled)
            return 0m;

        // Use one timestamp for every segment so an active session is priced
        // against a consistent point in time.
        var calculationTime = calculateUpTo ?? GhostClock.UtcNow;

        var billableSegments = _segments.Select(segment =>
            (segment.GetBillableDuration(calculationTime), segment.AppliedHourlyRate));

        return SessionBillingCalculator.CalculateTotalAmount(billableSegments);
    }

    public bool IsWithinGracePeriod(TimeSpan gracePeriod)
    {
        if (gracePeriod < TimeSpan.Zero)
            throw new BusinessRuleValidationException("Grace period cannot be negative.");

        return (GhostClock.UtcNow - CreatedAt) <= gracePeriod;
    }

    /// <summary>
    /// The system was down from <paramref name="lastSavedAt"/> to <paramref name="recoveredAt"/>. The outage is stored as
    /// a closed pause (not billed) and the session waits for an Admin to set the real end time. Idempotent per outage.
    /// </summary>
    public void MarkPowerOutage(DateTimeOffset lastSavedAt, DateTimeOffset recoveredAt)
    {
        if (Status != SessionStatus.Active)
            return;
        if (recoveredAt <= lastSavedAt)
            throw new BusinessRuleValidationException("Recovery time must be after the last saved time.");

        var segment = GetActiveSegment();
        if (segment is null)
            return;

        if (!segment.IsPaused)
            segment.AddClosedPause(PowerOutageReason, lastSavedAt, recoveredAt);

        NeedsReview = true;
        // Keep the earliest outage start if several outages happen before the Admin reviews.
        OutageStartedAt = OutageStartedAt is { } existing && existing < lastSavedAt ? existing : lastSavedAt;
        OutageEndedAt = recoveredAt;
        MarkAsUpdated();
    }

    /// <summary>Admin decision: the session really ended at <paramref name="actualEnd"/>. Closes it and clears the review flag.</summary>
    public void ApproveAfterOutage(Guid adminUserId, Guid endShiftId, DateTimeOffset actualEnd, DateTimeOffset now)
    {
        if (Status != SessionStatus.Active || !NeedsReview)
            throw new BusinessRuleValidationException("This session is not waiting for an outage review.");
        if (adminUserId == Guid.Empty || endShiftId == Guid.Empty)
            throw new BusinessRuleValidationException("Reviewer and end shift are required.");
        if (actualEnd > now)
            throw new BusinessRuleValidationException("The end time cannot be in the future.");

        var segment = GetActiveSegment()
            ?? throw new BusinessRuleValidationException("No active segment to end.");

        segment.EndAt(actualEnd);

        Status = SessionStatus.Completed;
        EndShiftId = endShiftId;
        NeedsReview = false;
        ReviewedById = adminUserId;
        ReviewedAt = now;
        MarkAsUpdated();
    }

    /// <summary>
    /// Automatic close after a power cut: the session ends at the last saved moment, so the outage is never billed and nothing
    /// waits for an Admin. The Admin still gets an after-the-fact notice (ReviewedAt stays empty until acknowledged).
    /// </summary>
    public void CloseAfterOutage(Guid? endShiftId)
    {
        if (Status != SessionStatus.Active || OutageStartedAt is not { } outageStart)
            throw new BusinessRuleValidationException("This session was not interrupted by a power outage.");

        var segment = GetActiveSegment() ?? throw new BusinessRuleValidationException("No active segment to end.");

        // The session ends at the last saved moment, and never later than the time the customer chose: if the chosen
        // limit had already run out before the cut, it ends at the limit, exactly where the timed sweep would have
        // ended it. Otherwise the same session would bill differently depending on which path won.
        var end = outageStart;
        if (GetTimeLimitEndsAt(outageStart) is { } limitEndsAt && limitEndsAt < end)
            end = limitEndsAt;

        segment.EndAt(end < segment.StartedAt ? segment.StartedAt : end);

        Status = SessionStatus.Completed;
        EndShiftId = endShiftId;
        NeedsReview = false;
        MarkAsUpdated();
    }

    /// <summary>The Admin saw the outage notice. Never blocks anything.</summary>
    public void AcknowledgeOutage(Guid adminUserId, DateTimeOffset now)
    {
        if (OutageStartedAt is null || Status != SessionStatus.Completed || ReviewedAt is not null)
            throw new BusinessRuleValidationException("This session has no outage notice waiting.");
        if (adminUserId == Guid.Empty)
            throw new BusinessRuleValidationException("The reviewer is required.");
        ReviewedById = adminUserId;
        ReviewedAt = now;
        MarkAsUpdated();
    }

    /// <summary>
    /// The chosen time has already run out: the sweep is closing the session at that exact moment, so nothing may
    /// start a fresh segment. Without this a move to another device (or a play-type change) in the seconds between the
    /// limit and the sweep started a segment after the end time, and every sweep afterwards refused to close the
    /// session at all: the device stayed busy and the bill kept growing until someone ended it by hand. More time is
    /// given with <see cref="ExtendTimeLimit"/> before the limit arrives, never by playing past it.
    /// </summary>
    private void EnsurePaidTimeNotExceeded(DateTimeOffset? now)
    {
        var at = now ?? GhostClock.UtcNow;
        if (GetTimeLimitEndsAt(at) is { } endsAt && at >= endsAt)
            throw new BusinessRuleValidationException(
                "This session's time limit has run out. Extend the time, or end the session and start a new one.");
    }

    private void EnsureSessionIsActive()
    {
        if (NeedsReview)
            throw new BusinessRuleValidationException(
                "This session is waiting for an Admin review after a power outage.");

        if (Status != SessionStatus.Active)
        {
            throw new BusinessRuleValidationException($"Cannot perform this action because session is {Status}.");
        }
    }
}
