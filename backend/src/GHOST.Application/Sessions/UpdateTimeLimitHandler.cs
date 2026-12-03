using GHOST.Application.Abstractions.Auditing;
using GHOST.Application.Abstractions.CurrentUser;
using GHOST.Application.Abstractions.Persistence;
using GHOST.Application.Common.Exceptions;
using GHOST.Application.Common.Result;
using GHOST.Domain.Enums;
using GHOST.Domain.Exceptions;

namespace GHOST.Application.Sessions;

public sealed record UpdateTimeLimitCommand(Guid SessionId, int? ExtraMinutes, bool MakeOpenEnded);

/// <summary>
/// The at-limit choice: the staff asks the player, then either adds a fixed extra duration or switches
/// the session to open-ended. The session never force-closes; ending is the existing complete flow.
/// Extra time bills at the session's normal rate, unchanged.
/// </summary>
public sealed class UpdateTimeLimitHandler
{
    private readonly ISessionRepository _sessions;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IAuditTrail? _audit;
    private readonly ICurrentUser? _currentUser;

    public UpdateTimeLimitHandler(ISessionRepository sessions, IUnitOfWork unitOfWork, IAuditTrail? audit = null, ICurrentUser? currentUser = null)
    {
        _sessions = sessions;
        _unitOfWork = unitOfWork;
        _audit = audit;
        _currentUser = currentUser;
    }

    public async Task<Result<int?>> HandleAsync(UpdateTimeLimitCommand command, CancellationToken cancellationToken = default)
    {
        if (command.MakeOpenEnded == (command.ExtraMinutes is not null))
            return Result<int?>.Failure("Choose either extra time or open-ended, not both.");

        var session = await _sessions.GetByIdAsync(command.SessionId, cancellationToken);
        if (session is null)
            return Result<int?>.Failure("Session was not found.");
        if (session.Status != SessionStatus.Active)
            return Result<int?>.Failure("Only an active session can change its time limit.");

        try
        {
            if (command.MakeOpenEnded)
            {
                session.MakeOpenEnded();
                OperationAudit.Record(_audit, _currentUser, "Session.TimeLimitCleared", "Session", session.Id, null);
            }
            else
            {
                session.ExtendTimeLimit(command.ExtraMinutes!.Value);
                OperationAudit.Record(_audit, _currentUser, "Session.TimeLimitExtended", "Session", session.Id,
                    new { extraMinutes = command.ExtraMinutes, newLimit = session.TimeLimitMinutes });
            }

            await _unitOfWork.SaveChangesAsync(cancellationToken);
            return Result<int?>.Success(session.TimeLimitMinutes);
        }
        catch (BusinessRuleValidationException exception)
        {
            return Result<int?>.Failure(exception.Message);
        }
        catch (PersistenceConflictException exception)
        {
            return Result<int?>.Failure(exception.Message);
        }
    }
}
