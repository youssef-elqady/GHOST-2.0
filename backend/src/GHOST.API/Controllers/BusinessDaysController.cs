using GHOST.API.Contracts;
using GHOST.API.Contracts.BusinessDays;
using GHOST.Application.BusinessDays.CloseShift;
using GHOST.Application.BusinessDays.EnsureOpen;
using GHOST.Application.BusinessDays.OpenBusinessDay;
using GHOST.Application.BusinessDays.OpenShift;
using GHOST.API.Security;
using GHOST.Application.Abstractions.CurrentUser;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GHOST.API.Controllers;

[ApiController]
[Authorize(Policy = AuthorizationPolicies.StaffOrAdmin)]
[Route("api/business-days")]
public sealed class BusinessDaysController : ControllerBase
{
    private readonly OpenBusinessDayHandler _openBusinessDayHandler;
    private readonly OpenShiftHandler _openShiftHandler;
    private readonly EnsureOpenBusinessDayHandler _ensureOpenHandler;
    private readonly TimeProvider _time;
    private readonly CloseShiftHandler _closeShiftHandler;
    private readonly ICurrentUser _currentUser;
    private readonly ShiftAccess _shiftAccess;
    private readonly GHOST.API.Backup.ShiftCloseBackupTrigger _backupTrigger;

    public BusinessDaysController(
        OpenBusinessDayHandler openBusinessDayHandler,
        OpenShiftHandler openShiftHandler,
        EnsureOpenBusinessDayHandler ensureOpenHandler,
        TimeProvider time,
        CloseShiftHandler closeShiftHandler,
        ICurrentUser currentUser,
        ShiftAccess shiftAccess,
        GHOST.API.Backup.ShiftCloseBackupTrigger backupTrigger)
    {
        _backupTrigger = backupTrigger;
        _currentUser = currentUser;
        _shiftAccess = shiftAccess;
        _openBusinessDayHandler = openBusinessDayHandler;
        _openShiftHandler = openShiftHandler;
        _ensureOpenHandler = ensureOpenHandler;
        _time = time;
        _closeShiftHandler = closeShiftHandler;
    }

    public sealed record OpenShiftRequest(Guid? StaffUserId, decimal? OpeningCash);
    public sealed record CloseShiftRequest(decimal? ActualCash, string? ClosingReason, bool DeficitAsStaffDebt = false);

    [Authorize(Policy = AuthorizationPolicies.AdminOnly)]
    [HttpPost]
    public async Task<IActionResult> OpenBusinessDay(
        [FromBody] OpenBusinessDayRequest request,
        CancellationToken cancellationToken)
    {
        if (request.BusinessDate is not { } businessDate)
            return RequestField.Missing("businessDate");

        var result = await _openBusinessDayHandler.HandleAsync(
            new OpenBusinessDayCommand(businessDate),
            cancellationToken);

        if (!result.IsSuccess)
        {
            return Conflict(new { error = result.Error });
        }

        return StatusCode(
            StatusCodes.Status201Created,
            new
            {
                businessDayId = result.Value,
                businessDate
            });
    }

    [HttpPost("{businessDayId:guid}/shifts/{shiftId:guid}/close")]
    public async Task<IActionResult> CloseShift(
        Guid businessDayId,
        Guid shiftId,
        [FromBody] CloseShiftRequest request,
        CancellationToken cancellationToken)
    {
        // The counted cash is the whole point of the close: a body without it used to count as an empty drawer, which is
        // a shortage and a reason request rather than the contract mistake it is.
        if (request.ActualCash is not { } actualCash)
            return RequestField.Missing("actualCash");

        if (!await _shiftAccess.CanCloseShiftAsync(shiftId, cancellationToken))
            return Forbid();

        var result = await _closeShiftHandler.HandleAsync(
            new CloseShiftCommand(
                businessDayId,
                shiftId,
                actualCash,
                request.ClosingReason,
                request.DeficitAsStaffDebt),
            cancellationToken);

        if (!result.IsSuccess)
        {
            // Staff count blind: a shortage that needs a reason is reported without the expected cash or the difference.
            if (!_currentUser.IsAdmin && result.Error is not null
                && result.Error.StartsWith("A closing reason is required", StringComparison.Ordinal))
            {
                return BadRequest(new { error = "Closing reason required: the counted cash is below the required amount.", code = "ReasonRequired" });
            }

            return BadRequest(new { error = result.Error });
        }

        // Fire and forget: the close is already saved, and the backup reports its own outcome.
        if (_currentUser.UserId is { } closer)
            _ = _backupTrigger.FireAsync(closer);

        // The Admin sees every figure. Staff get only whether the count was below the required amount.
        if (!_currentUser.IsAdmin)
        {
            var closed = result.Value!;
            return Ok(new
            {
                shiftId = closed.ShiftId,
                status = closed.Status,
                closingReason = closed.ClosingReason,
                belowRequired = closed.CashDifference < 0,
                staffDebtRecorded = closed.StaffDebtId is not null
            });
        }

        return Ok(result.Value);
    }

    /// <summary>Staff or Admin: returns the open business day, opening today's if none is open. The venue opens every day.</summary>
    [HttpPost("ensure-open")]
    public async Task<IActionResult> EnsureOpenBusinessDay(CancellationToken cancellationToken)
    {
        // The venue's day follows the Cairo clock, never the machine's own time-zone setting.
        var today = GHOST.Application.Common.VenueClock.Today(_time.GetUtcNow());
        var result = await _ensureOpenHandler.HandleAsync(today, cancellationToken);
        if (!result.IsSuccess)
        {
            return Conflict(new { error = result.Error });
        }

        return Ok(new { businessDayId = result.Value });
    }

    [HttpPost("{businessDayId:guid}/shifts")]
    public async Task<IActionResult> OpenShift(
        Guid businessDayId,
        [FromBody] OpenShiftRequest request,
        CancellationToken cancellationToken)
    {
        // Staff can only open a shift for themselves; only Admin may open one for someone else.
        var actorId = _currentUser.UserId;
        if (actorId is null)
            return Unauthorized();

        if (request.StaffUserId is not { } staffUserId)
            return RequestField.Missing("staffUserId");
        // The drawer holds what the last shift counted, and zero is a real opening (the first shift of a fresh till).
        if (request.OpeningCash is not { } openingCash)
            return RequestField.Missing("openingCash");

        if (!_currentUser.IsAdmin && staffUserId != actorId.Value)
            return Forbid();

        var result = await _openShiftHandler.HandleAsync(
            new OpenShiftCommand(
                businessDayId,
                staffUserId,
                openingCash),
            cancellationToken);

        if (!result.IsSuccess)
        {
            return BadRequest(new { error = result.Error });
        }

        return StatusCode(
            StatusCodes.Status201Created,
            new { shiftId = result.Value });
    }
}
