using GHOST.Application.Abstractions.Auditing;
using GHOST.Application.Abstractions.CurrentUser;
using GHOST.Application.Abstractions.Persistence;
using GHOST.Application.Common.Exceptions;
using GHOST.Application.Common.Result;
using GHOST.Domain.Exceptions;

namespace GHOST.Application.BusinessDays.OpenShift;

public sealed record OpenShiftCommand(
    Guid BusinessDayId,
    Guid StaffUserId,
    decimal OpeningCash);

public sealed class OpenShiftHandler
{
    private readonly IBusinessDayRepository _businessDayRepository;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IAuditTrail? _audit;
    private readonly ICurrentUser? _currentUser;
    private readonly IShiftRepository? _shifts;

    public OpenShiftHandler(
        IBusinessDayRepository businessDayRepository,
        IUnitOfWork unitOfWork,
        IAuditTrail? audit = null,
        ICurrentUser? currentUser = null,
        IShiftRepository? shifts = null)
    {
        _businessDayRepository = businessDayRepository;
        _unitOfWork = unitOfWork;
        _audit = audit;
        _currentUser = currentUser;
        _shifts = shifts;
    }

    public async Task<Result<Guid>> HandleAsync(
        OpenShiftCommand command,
        CancellationToken cancellationToken = default)
    {
        if (command.BusinessDayId == Guid.Empty || command.StaffUserId == Guid.Empty)
            return Result<Guid>.Failure("BusinessDayId and StaffUserId are required.");

        var businessDay = await _businessDayRepository.GetForShiftOpeningAsync(
            command.BusinessDayId, cancellationToken);

        if (businessDay is null)
            return Result<Guid>.Failure("Business day was not found.");

        // Owner's rule (3 Dec 2026, 16:46 and 19:13): the drawer holds what the previous shift counted, less anything the
        // owner collected from it afterwards, so the next shift opens with exactly that. Less means the drawer does not have
        // it; more means opening with money that is not there. This is the same figure the shift screen prefills.
        if (_shifts is not null)
        {
            // No shift has ever closed: the owner's rule treats the drawer as 0, so the first shift opens at 0.
            var inDrawer = await _shifts.CashInDrawerNowAsync(cancellationToken) ?? 0m;
            var expected = inDrawer.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);
            if (command.OpeningCash < inDrawer)
                return Result<Guid>.Failure($"The drawer holds {expected} now. Open with that amount.");
            if (command.OpeningCash > inDrawer)
                return Result<Guid>.Failure($"The drawer holds less than that: {expected} is in it now. Recheck what is in the drawer.");
        }

        try
        {
            var shift = businessDay.OpenShift(command.StaffUserId, command.OpeningCash);
            OperationAudit.Record(_audit, _currentUser, "Shift.Opened", "Shift", shift.Id,
                new { command.BusinessDayId, staffUserId = command.StaffUserId, openingCash = command.OpeningCash });
            await _unitOfWork.SaveChangesAsync(cancellationToken);
            return Result<Guid>.Success(shift.Id);
        }
        catch (BusinessRuleValidationException exception)
        {
            return Result<Guid>.Failure(exception.Message);
        }
        catch (PersistenceConflictException)
        {
            // The single-register rule (one open shift at a time) is enforced by a unique index; say so plainly.
            return Result<Guid>.Failure("Another shift is already open on the register: this opening conflicts with it.");
        }
    }
}
