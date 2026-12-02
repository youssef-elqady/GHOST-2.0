using GHOST.Application.Abstractions.Auditing;
using GHOST.Application.Abstractions.CurrentUser;
using GHOST.Application.Abstractions.Persistence;
using GHOST.Application.Common.Exceptions;
using GHOST.Application.Common.Result;
using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Domain.Exceptions;

namespace GHOST.Application.Sessions;

public sealed record TransferSessionCommand(
    Guid SessionId,
    Guid NewDeviceId,
    PlayType PlayType);

public sealed class TransferSessionHandler
{
    private readonly ISessionRepository _sessionRepository;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IAuditTrail? _audit;
    private readonly ICurrentUser? _currentUser;

    public TransferSessionHandler(
        ISessionRepository sessionRepository,
        IUnitOfWork unitOfWork,
        IAuditTrail? audit = null,
        ICurrentUser? currentUser = null)
    {
        _sessionRepository = sessionRepository;
        _unitOfWork = unitOfWork;
        _audit = audit;
        _currentUser = currentUser;
    }

    public async Task<Result<SessionSnapshot>> HandleAsync(
        TransferSessionCommand command,
        CancellationToken cancellationToken = default)
    {
        if (command.SessionId == Guid.Empty || command.NewDeviceId == Guid.Empty)
            return Result<SessionSnapshot>.Failure("SessionId and NewDeviceId are required.");

        var session = await _sessionRepository.GetByIdAsync(
            command.SessionId, cancellationToken);

        if (session is null)
            return Result<SessionSnapshot>.Failure("Session was not found.");

        if (session.Status != SessionStatus.Active)
            return Result<SessionSnapshot>.Failure("Only an active session can be transferred.");

        var currentSegment = session.GetActiveSegment();
        if (currentSegment is null)
            return Result<SessionSnapshot>.Failure("Session has no active device segment.");

        if (currentSegment.Pauses.Any(pause => pause.IsActive))
            return Result<SessionSnapshot>.Failure(
                "Resume the session before transferring it to another device.");

        if (currentSegment.DeviceId == command.NewDeviceId)
            return Result<SessionSnapshot>.Failure("Cannot transfer to the same device.");

        var currentDevice = await _sessionRepository.GetDeviceForStartAsync(
            currentSegment.DeviceId, cancellationToken);
        if (currentDevice is null)
            return Result<SessionSnapshot>.Failure("Current device was not found.");

        var destination = await _sessionRepository.GetDeviceForStartAsync(
            command.NewDeviceId, cancellationToken);
        if (destination is null)
            return Result<SessionSnapshot>.Failure("Destination device was not found.");

        if (destination.Status != DeviceStatus.Available)
            return Result<SessionSnapshot>.Failure(
                "Destination device must be available before transfer.");

        try
        {
            // A session that started at the special rate keeps it on the new device when that device has one; otherwise the normal rate.
            // A movie session moved to a device that has no movie rate becomes a normal play session (single) automatically.
            var playType = command.PlayType == PlayType.Movie && !destination.HasRate(PlayType.Movie) ? PlayType.Single : command.PlayType;
            var appliedRate = session.UsesSpecialPrice
                ? destination.GetSpecialRate(playType) ?? destination.GetRate(playType)
                : destination.GetRate(playType);

            // Apply all three domain changes in one unit of work. The database
            // uniqueness constraints protect against concurrent transfers/starts.
            session.TransferToDevice(destination.Id, playType, appliedRate);
            currentDevice.MarkAsAvailable();
            destination.MarkAsRunning(playType);

            OperationAudit.Record(_audit, _currentUser, "Session.Transferred", "Session", session.Id,
                new { fromDeviceId = currentDevice.Id, toDeviceId = destination.Id, playType = playType.ToString(), rate = appliedRate });
            await _unitOfWork.SaveChangesAsync(cancellationToken);

            return Result<SessionSnapshot>.Success(new SessionSnapshot(
                session.Id,
                destination.Id,
                "Running",
                session.GetTotalAmount(),
                (long)session.GetTotalBillableDuration().TotalSeconds));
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
