using GHOST.Application.Abstractions.Auditing;
using GHOST.Application.Abstractions.CurrentUser;
using GHOST.Application.Abstractions.Persistence;
using GHOST.Application.Common.Exceptions;
using GHOST.Application.Common.Result;
using GHOST.Domain.Enums;
using GHOST.Domain.Exceptions;

namespace GHOST.Application.Sessions;

public sealed record ChangePlayTypeCommand(Guid SessionId, PlayType PlayType);

/// <summary>Switch a running session between play and movie on the same device. Each part is billed at its own rate.</summary>
public sealed class ChangePlayTypeHandler
{
    private readonly ISessionRepository _sessions;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IAuditTrail? _audit;
    private readonly ICurrentUser? _currentUser;

    public ChangePlayTypeHandler(ISessionRepository sessions, IUnitOfWork unitOfWork, IAuditTrail? audit = null, ICurrentUser? currentUser = null)
    {
        _sessions = sessions;
        _unitOfWork = unitOfWork;
        _audit = audit;
        _currentUser = currentUser;
    }

    public async Task<Result<SessionSnapshot>> HandleAsync(ChangePlayTypeCommand command, CancellationToken cancellationToken = default)
    {
        if (!Enum.IsDefined(command.PlayType))
            return Result<SessionSnapshot>.Failure("PlayType is invalid.");

        var session = await _sessions.GetByIdAsync(command.SessionId, cancellationToken);
        if (session is null)
            return Result<SessionSnapshot>.Failure("Session was not found.");
        if (session.Status != SessionStatus.Active)
            return Result<SessionSnapshot>.Failure("Only an active session can change its play type.");

        var segment = session.GetActiveSegment();
        if (segment is null)
            return Result<SessionSnapshot>.Failure("Session has no active device segment.");

        var device = await _sessions.GetDeviceForStartAsync(segment.DeviceId, cancellationToken);
        if (device is null)
            return Result<SessionSnapshot>.Failure("Current device was not found.");

        try
        {
            var rate = session.UsesSpecialPrice
                ? device.GetSpecialRate(command.PlayType) ?? device.GetRate(command.PlayType)
                : device.GetRate(command.PlayType);
            session.ChangePlayType(command.PlayType, rate);

            OperationAudit.Record(_audit, _currentUser, "Session.PlayTypeChanged", "Session", session.Id,
                new { deviceId = device.Id, from = segment.PlayType.ToString(), to = command.PlayType.ToString(), rate });
            await _unitOfWork.SaveChangesAsync(cancellationToken);

            return Result<SessionSnapshot>.Success(new SessionSnapshot(
                session.Id, device.Id, "Running", session.GetTotalAmount(), (long)session.GetTotalBillableDuration().TotalSeconds));
        }
        catch (BusinessRuleValidationException exception)
        {
            return Result<SessionSnapshot>.Failure(exception.Message);
        }
        catch (PersistenceConflictException exception)
        {
            return Result<SessionSnapshot>.Failure(exception.Message);
        }
    }
}
