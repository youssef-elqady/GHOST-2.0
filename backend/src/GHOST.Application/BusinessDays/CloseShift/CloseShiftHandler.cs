using GHOST.Application.Abstractions.Auditing;
using GHOST.Application.Abstractions.CurrentUser;
using GHOST.Application.Abstractions.Persistence;
using GHOST.Application.Common.Exceptions;
using GHOST.Application.Common.Result;
using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Domain.Exceptions;

namespace GHOST.Application.BusinessDays.CloseShift;

public sealed record CloseShiftCommand(
    Guid BusinessDayId,
    Guid ShiftId,
    decimal ActualCash,
    string? ClosingReason);

public sealed record ClosedShiftSnapshot(
    Guid ShiftId,
    string Status,
    decimal ExpectedCash,
    decimal ActualCash,
    decimal CashDifference,
    string? ClosingReason);

public sealed class CloseShiftHandler
{
    private readonly IBusinessDayRepository _businessDayRepository;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IAuditTrail? _audit;
    private readonly ICurrentUser? _currentUser;
    private readonly IUninvoicedSessionGuard? _uninvoiced;

    public CloseShiftHandler(
        IBusinessDayRepository businessDayRepository,
        IUnitOfWork unitOfWork,
        IAuditTrail? audit = null,
        ICurrentUser? currentUser = null,
        IUninvoicedSessionGuard? uninvoiced = null)
    {
        _uninvoiced = uninvoiced;
        _businessDayRepository = businessDayRepository;
        _unitOfWork = unitOfWork;
        _audit = audit;
        _currentUser = currentUser;
    }

    public async Task<Result<ClosedShiftSnapshot>> HandleAsync(
        CloseShiftCommand command,
        CancellationToken cancellationToken = default)
    {
        if (command.BusinessDayId == Guid.Empty || command.ShiftId == Guid.Empty)
            return Result<ClosedShiftSnapshot>.Failure("BusinessDayId and ShiftId are required.");

        var businessDay = await _businessDayRepository.GetForShiftOpeningAsync(
            command.BusinessDayId, cancellationToken);

        if (businessDay is null)
            return Result<ClosedShiftSnapshot>.Failure("Business day was not found.");

        var shift = businessDay.Shifts.FirstOrDefault(item => item.Id == command.ShiftId);
        if (shift is null)
            return Result<ClosedShiftSnapshot>.Failure("Shift was not found in this business day.");

        // A session that ended in this shift must be invoiced first, or its money would be lost when the drawer is counted.
        // Running (active or paused) sessions are NOT checked: sessions may span a handover by design.
        if (_uninvoiced is not null && shift.Status == ShiftStatus.Open)
        {
            var pending = await _uninvoiced.CountCompletedWithoutInvoiceAsync(shift.Id, cancellationToken);
            if (pending > 0)
                return Result<ClosedShiftSnapshot>.Failure(
                    $"This shift has completed sessions that are not invoiced yet ({pending}). Invoice them before closing the shift.");
        }

        try
        {
            shift.Close(command.ActualCash, command.ClosingReason);
            OperationAudit.Record(_audit, _currentUser, "Shift.Closed", "Shift", shift.Id,
                new { command.BusinessDayId, expectedCash = shift.ExpectedCash, actualCash = shift.ActualCash, difference = shift.CashDifference, reason = shift.ClosingReason });
            await _unitOfWork.SaveChangesAsync(cancellationToken);

            return Result<ClosedShiftSnapshot>.Success(new ClosedShiftSnapshot(
                shift.Id,
                shift.Status.ToString(),
                shift.ExpectedCash,
                shift.ActualCash!.Value,
                shift.CashDifference!.Value,
                shift.ClosingReason));
        }
        catch (BusinessRuleValidationException exception)
        {
            return Result<ClosedShiftSnapshot>.Failure(exception.Message);
        }
        catch (PersistenceConflictException exception)
        {
            return Result<ClosedShiftSnapshot>.Failure(exception.Message);
        }
    }
}
