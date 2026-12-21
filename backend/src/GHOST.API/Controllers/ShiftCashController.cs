using GHOST.API.Contracts;
using GHOST.API.Security;
using GHOST.Application.Abstractions.CurrentUser;
using GHOST.Application.Cash;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GHOST.API.Controllers;

/// <summary>
/// Cash drawer of a shift. Staff see and change only their own open shift; the actor is
/// always taken from the authenticated token, never from the request body.
/// </summary>
[ApiController]
[Authorize(Policy = AuthorizationPolicies.StaffOrAdmin)]
[Route("api/shifts/{shiftId:guid}/cash")]
public sealed class ShiftCashController : ControllerBase
{
    private readonly ShiftCashHandler _handler;
    private readonly ShiftAccess _shiftAccess;
    private readonly ICurrentUser _currentUser;
    private readonly AcknowledgeHandoverHandler _handoverHandler;

    public ShiftCashController(
        AcknowledgeHandoverHandler handoverHandler,
        ShiftCashHandler handler,
        ShiftAccess shiftAccess,
        ICurrentUser currentUser)
    {
        _handoverHandler = handoverHandler;
        _handler = handler;
        _shiftAccess = shiftAccess;
        _currentUser = currentUser;
    }

    public sealed record ExpenseRequest(
        decimal? Amount,
        string? Category,
        string? Reason,
        string? IdempotencyKey);

    public sealed record WithdrawalRequest(
        decimal? Amount,
        WithdrawalCategory? Category,
        string? Reason,
        Guid? BeneficiaryUserId,
        string? IdempotencyKey,
        string? CategoryName = null);

    public sealed record AcknowledgeHandoverRequest(
        Guid? FromShiftId,
        decimal? ReceivedCash,
        string? Note);

    /// <summary>
    /// The Admin (route shift = the incoming open shift) confirms the cash received from
    /// the previous, closed shift. A difference needs a note and is audited.
    /// </summary>
    [HttpPost("handover/acknowledge")]
    [Authorize(Policy = AuthorizationPolicies.AdminOnly)]
    public async Task<IActionResult> AcknowledgeHandover(
        Guid shiftId,
        [FromBody] AcknowledgeHandoverRequest request,
        CancellationToken cancellationToken)
    {
        var actorId = _currentUser.UserId;
        if (actorId is null)
            return Unauthorized();

        if (request.FromShiftId is not { } fromShiftId)
            return RequestField.Missing("fromShiftId");
        // A counted zero is a real handover (the previous drawer held nothing), so only presence is decided here.
        if (request.ReceivedCash is not { } receivedCash)
            return RequestField.Missing("receivedCash");

        if (!await _shiftAccess.CanOperateOnShiftAsync(shiftId, cancellationToken))
            return Forbid();

        var result = await _handoverHandler.HandleAsync(
            new AcknowledgeHandoverCommand(
                fromShiftId,
                shiftId,
                actorId.Value,
                receivedCash,
                request.Note),
            cancellationToken);

        return result.IsSuccess
            ? StatusCode(StatusCodes.Status201Created, result.Value)
            : BadRequest(new { error = result.Error });
    }

    /// <summary>The drawer ledger and expected cash are for the Admin only. Staff count blind.</summary>
    [HttpGet]
    [Authorize(Policy = AuthorizationPolicies.AdminOnly)]
    public async Task<IActionResult> GetSummary(Guid shiftId, CancellationToken cancellationToken)
    {
        // AdminOnly above is what keeps the drawer closed to staff, blind counting included. This second check is the
        // ownership guard that would still hold if the endpoint were ever opened to the shift's owner - a closed shift
        // can still be read by the person who closed it - so it is CanCloseShiftAsync, not CanOperateOnShiftAsync.
        if (!await _shiftAccess.CanCloseShiftAsync(shiftId, cancellationToken))
            return Forbid();

        var result = await _handler.GetSummaryAsync(shiftId, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : NotFound(new { error = result.Error });
    }

    [HttpPost("expenses")]
    public async Task<IActionResult> RecordExpense(
        Guid shiftId,
        [FromBody] ExpenseRequest request,
        CancellationToken cancellationToken)
    {
        var actorId = _currentUser.UserId;
        if (actorId is null)
            return Unauthorized();

        if (request.Amount is not { } expenseAmount)
            return RequestField.Missing("amount");

        if (!await _shiftAccess.CanOperateOnShiftAsync(shiftId, cancellationToken))
            return Forbid();

        var result = await _handler.RecordExpenseAsync(
            new RecordExpenseCommand(
                shiftId,
                actorId.Value,
                expenseAmount,
                request.Category ?? string.Empty,
                request.Reason ?? string.Empty,
                request.IdempotencyKey),
            cancellationToken);

        return MovementReply(result);
    }

    /// <summary>
    /// The Admin gets the full reply. Staff count blind: the reply carries no expected cash, and a "drawer is short"
    /// refusal does not say how much the drawer holds.
    /// </summary>
    private IActionResult MovementReply(GHOST.Application.Common.Result.Result<CashMovementSnapshot> result)
    {
        if (_currentUser.IsAdmin)
        {
            return result.IsSuccess
                ? StatusCode(StatusCodes.Status201Created, result.Value)
                : BadRequest(new { error = result.Error });
        }

        if (result.IsSuccess)
        {
            var m = result.Value!;
            return StatusCode(StatusCodes.Status201Created, new { transactionId = m.TransactionId, type = m.Type, amount = m.Amount });
        }

        var error = result.Error is not null
            && result.Error.StartsWith("The drawer does not hold enough cash", StringComparison.Ordinal)
            ? "The drawer does not hold enough cash for this movement."
            : result.Error;
        return BadRequest(new { error });
    }

    /// <summary>
    /// Staff: what you recorded against your own open shift (advances and purchases). No balance, no totals, and not the
    /// Admin's entries on the same drawer. Admin: every entry on the shift.
    /// </summary>
    [HttpGet("withdrawals")]
    public async Task<IActionResult> ListWithdrawals(Guid shiftId, CancellationToken cancellationToken)
    {
        if (_currentUser.UserId is not { } actorId)
            return Unauthorized();

        if (!await _shiftAccess.CanOperateOnShiftAsync(shiftId, cancellationToken))
            return Forbid();

        var result = await _handler.GetWithdrawalsAsync(
            shiftId, cancellationToken, _currentUser.IsAdmin ? null : actorId);
        return result.IsSuccess ? Ok(result.Value) : NotFound(new { error = result.Error });
    }

    [HttpPost("withdrawals")]
    public async Task<IActionResult> RecordWithdrawal(
        Guid shiftId,
        [FromBody] WithdrawalRequest request,
        CancellationToken cancellationToken)
    {
        var actorId = _currentUser.UserId;
        if (actorId is null)
            return Unauthorized();

        if (request.Amount is not { } withdrawalAmount)
            return RequestField.Missing("amount");
        if (request.Category is not { } category)
            return RequestField.Missing("category");

        // A cashier binds the withdrawal to himself. A request that names somebody else is refused outright rather than
        // quietly re-pointed at the caller (owner, 20 Dec 2026), in every category and not only advances (owner, 21 Dec 2026),
        // and nothing is written. An empty GUID is not a person: it is how "nobody named" arrives from a client that always
        // sends the field, so that withdrawal is the cashier's own and the system names him as its beneficiary.
        if (!_currentUser.IsAdmin && request.BeneficiaryUserId is { } named && named != Guid.Empty && named != actorId.Value)
            return StatusCode(StatusCodes.Status403Forbidden,
                new { error = "A cashier can only record an advance for himself." });

        if (!await _shiftAccess.CanOperateOnShiftAsync(shiftId, cancellationToken))
            return Forbid();

        var result = await _handler.RecordWithdrawalAsync(
            new RecordWithdrawalCommand(
                shiftId,
                actorId.Value,
                withdrawalAmount,
                category,
                request.Reason ?? string.Empty,
                // Staff can only take an advance for themselves; only the Admin may name someone else.
                _currentUser.IsAdmin ? request.BeneficiaryUserId : actorId.Value,
                request.IdempotencyKey,
                request.CategoryName),
            cancellationToken);

        return MovementReply(result);
    }
}
