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
    string? ClosingReason,
    bool DeficitAsStaffDebt = false);

public sealed record ClosedShiftSnapshot(
    Guid ShiftId,
    string Status,
    decimal ExpectedCash,
    decimal ActualCash,
    decimal CashDifference,
    string? ClosingReason,
    Guid? StaffDebtId = null);

public sealed class CloseShiftHandler
{
    private readonly IBusinessDayRepository _businessDayRepository;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IAuditTrail? _audit;
    private readonly ICurrentUser? _currentUser;
    private readonly IUninvoicedSessionGuard? _uninvoiced;
    private readonly GHOST.Application.Debts.IManualDebtStore? _debts;
    private readonly IStaffNameLookup? _names;
    private readonly ICarriedDrinkSettlement? _carriedDrinks;

    /// <summary>
    /// Every collaborator is required (owner's review, 4 Dec 2026). They used to be optional, so a registration that went
    /// missing made the handler quietly skip the uninvoiced-session guard, drop the audit row and lose who closed the shift
    /// - a close that looked fine and was not. A missing one now fails at construction instead.
    /// </summary>
    public CloseShiftHandler(
        IBusinessDayRepository businessDayRepository,
        IUnitOfWork unitOfWork,
        IAuditTrail audit,
        ICurrentUser currentUser,
        IUninvoicedSessionGuard uninvoiced,
        GHOST.Application.Debts.IManualDebtStore debts,
        IStaffNameLookup names,
        ICarriedDrinkSettlement? carriedDrinks = null)
    {
        _carriedDrinks = carriedDrinks;
        _businessDayRepository = businessDayRepository ?? throw new ArgumentNullException(nameof(businessDayRepository));
        _unitOfWork = unitOfWork ?? throw new ArgumentNullException(nameof(unitOfWork));
        _audit = audit ?? throw new ArgumentNullException(nameof(audit));
        _currentUser = currentUser ?? throw new ArgumentNullException(nameof(currentUser));
        _uninvoiced = uninvoiced ?? throw new ArgumentNullException(nameof(uninvoiced));
        _debts = debts ?? throw new ArgumentNullException(nameof(debts));
        _names = names ?? throw new ArgumentNullException(nameof(names));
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
            // Ticking "عليا" is itself the explanation: the shortage becomes a debt on the person who opened the shift,
            // so the system writes the reason and names them instead of asking the cashier to type it a second time.
            string? openerName = null;
            string? autoShortageReason = null;
            if (command.DeficitAsStaffDebt && string.IsNullOrWhiteSpace(command.ClosingReason)
                && command.ActualCash - shift.ExpectedCash < 0)
            {
                openerName = _names is null ? null : await _names.GetNameAsync(shift.StaffUserId, cancellationToken);
                var opener = string.IsNullOrWhiteSpace(openerName) ? "الموظف الذي فتح الشيفت" : openerName;
                autoShortageReason = $"عجز عند إغلاق الشيفت ({shift.OpenedAt:yyyy-MM-dd}) — دين على {opener}";
            }

            shift.Close(command.ActualCash, command.ClosingReason ?? autoShortageReason);
            OperationAudit.Record(_audit, _currentUser, "Shift.Closed", "Shift", shift.Id,
                new { command.BusinessDayId, expectedCash = shift.ExpectedCash, actualCash = shift.ActualCash, difference = shift.CashDifference, reason = shift.ClosingReason, openerId = shift.StaffUserId, openerName });

            // "عليا": the cashier chooses to carry the shortage as a personal debt instead of the house
            // absorbing it. Ledger-only: no cash moves; settlement later brings the money in.
            Guid? staffDebtId = null;
            if (command.DeficitAsStaffDebt && shift.CashDifference < 0)
            {
                if (_debts is null)
                    return Result<ClosedShiftSnapshot>.Failure("Deficit debts are not available in this setup.");
                var actor = _currentUser?.UserId ?? Guid.Empty;
                if (actor == Guid.Empty)
                    return Result<ClosedShiftSnapshot>.Failure("The acting user is required to record the deficit as a debt.");

                var name = openerName ?? (_names is null ? null : await _names.GetNameAsync(shift.StaffUserId, cancellationToken));
                var reason = autoShortageReason ?? $"عجز عند إغلاق الشيفت ({shift.OpenedAt:yyyy-MM-dd})";
                if (autoShortageReason is null && !string.IsNullOrWhiteSpace(shift.ClosingReason))
                    reason += $" — {shift.ClosingReason}";

                var debt = ManualDebt.Create(
                    string.IsNullOrWhiteSpace(name) ? "الموظف" : name,
                    customerId: null,
                    workerId: null,
                    amount: -shift.CashDifference!.Value,
                    reason: reason,
                    recordedById: actor);
                await _debts.AddAsync(debt, cancellationToken);
                OperationAudit.Record(_audit, _currentUser, "ManualDebt.Recorded", "ManualDebt", debt.Id,
                    new { debt.DebtorName, debt.Amount, source = "ShiftCloseDeficit", shiftId = shift.Id, openerId = shift.StaffUserId });
                staffDebtId = debt.Id;
            }

            // Owner, 6 Dec 2026: a drink from a cancelled session that nobody charged becomes a debt on the staff member who owned
            // the session ("دين على الموظف لحد ما نشوف حسابه فين"). It leaves the carried list in the same save, so it cannot be charged
            // on the till as well. Same debt path as the shortage above; no cash and no stock move.
            if (_carriedDrinks is not null && _debts is not null)
            {
                var waiting = await _carriedDrinks.TakeWaitingDrinksAsync(shift.Id, _currentUser?.UserId ?? shift.StaffUserId, cancellationToken);
                foreach (var drink in waiting)
                {
                    var ownerName = _names is null ? null : await _names.GetNameAsync(drink.OwnerUserId, cancellationToken);
                    var reason = $"مشروب جلسة ملغية بدون حساب: {drink.Summary}";
                    if (reason.Length > ManualDebt.MaxReasonLength)
                        reason = reason[..(ManualDebt.MaxReasonLength - 1)] + "…";
                    var drinkDebt = ManualDebt.Create(
                        string.IsNullOrWhiteSpace(ownerName) ? "الموظف" : ownerName,
                        customerId: null,
                        workerId: null,
                        amount: drink.Amount,
                        reason: reason,
                        recordedById: _currentUser?.UserId is { } who && who != Guid.Empty ? who : shift.StaffUserId);
                    await _debts.AddAsync(drinkDebt, cancellationToken);
                    OperationAudit.Record(_audit, _currentUser, "ManualDebt.Recorded", "ManualDebt", drinkDebt.Id,
                        new { drinkDebt.DebtorName, drinkDebt.Amount, source = "CancelledSessionDrinks", shiftId = shift.Id, sessionId = drink.SessionId, ownerId = drink.OwnerUserId });
                }
            }

            await _unitOfWork.SaveChangesAsync(cancellationToken);

            return Result<ClosedShiftSnapshot>.Success(new ClosedShiftSnapshot(
                shift.Id,
                shift.Status.ToString(),
                shift.ExpectedCash,
                shift.ActualCash!.Value,
                shift.CashDifference!.Value,
                shift.ClosingReason,
                staffDebtId));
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
