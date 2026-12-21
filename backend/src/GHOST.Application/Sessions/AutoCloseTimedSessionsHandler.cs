using System.Text.Json;
using GHOST.Application.Abstractions.Auditing;
using GHOST.Application.Abstractions.Persistence;
using GHOST.Domain.Exceptions;

namespace GHOST.Application.Sessions;

public sealed record AutoCloseResult(int Closed, int WaitingForShift);

/// <summary>
/// Closes a timed session by itself when its chosen time runs out, so the venue never leaves a device running past the
/// time the customer paid for (owner, 5 Dec 2026: "الجلسة تتقفل على الوقت بالظبط"). The close is the ordinary close:
/// the session ends at the exact moment its limit ends, the amount comes from the same billing calculator a manual end
/// uses, the device is freed, and the invoice is made the usual way at checkout. Nothing is charged here.
///
/// A session with no open shift is left alone and picked up by a later sweep: revenue always belongs to a shift, and the
/// venue rule is that a running session carries over to the next shift and is billed when the customer finishes.
/// Sessions waiting for an Admin's outage review are never touched; the outage owns their end time.
/// </summary>
public sealed class AutoCloseTimedSessionsHandler
{
    private readonly ISessionRepository _sessions;
    private readonly IUnitOfWork _unitOfWork;
    private readonly ISystemAuditTrail _systemAudit;

    public AutoCloseTimedSessionsHandler(
        ISessionRepository sessions,
        IUnitOfWork unitOfWork,
        ISystemAuditTrail systemAudit)
    {
        _sessions = sessions;
        _unitOfWork = unitOfWork;
        _systemAudit = systemAudit;
    }

    public async Task<AutoCloseResult> HandleAsync(DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        var active = await _sessions.ListActiveTimedSessionsAsync(cancellationToken);
        var due = active.Where(s => s.GetTimeLimitEndsAt(now) is { } endsAt && endsAt <= now).ToList();
        if (due.Count == 0)
            return new AutoCloseResult(0, 0);

        var openShiftId = await _sessions.GetOpenShiftIdAsync(cancellationToken);
        if (openShiftId is null)
            return new AutoCloseResult(0, due.Count);

        var closed = 0;
        foreach (var session in due)
        {
            if (session.NeedsReview)
                continue;

            var segment = session.GetActiveSegment();
            if (segment is null)
                continue;

            var endsAt = session.GetTimeLimitEndsAt(now);
            if (endsAt is null)
                continue;

            try
            {
                session.CloseAtTimeLimit(openShiftId.Value, now);
            }
            catch (BusinessRuleValidationException)
            {
                // Already ended by someone else between the read and here, or an end time that does not add up.
                continue;
            }

            await _sessions.ReleaseDeviceAsync(segment.DeviceId, cancellationToken);

            _systemAudit.Record(
                "Session.ClosedAtTimeLimit",
                "Session",
                session.Id.ToString(),
                JsonSerializer.Serialize(new
                {
                    timeLimitMinutes = session.TimeLimitMinutes,
                    endsAt,
                    closedAt = now,
                    endShiftId = openShiftId,
                    amount = session.GetTotalAmount(),
                    billableSeconds = (long)session.GetTotalBillableDuration().TotalSeconds
                }));
            closed++;
        }

        if (closed > 0)
            await _unitOfWork.SaveChangesAsync(cancellationToken);

        return new AutoCloseResult(closed, due.Count - closed);
    }
}
