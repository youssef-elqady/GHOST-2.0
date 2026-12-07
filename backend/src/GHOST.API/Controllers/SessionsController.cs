using GHOST.API.Contracts;
using GHOST.Application.Abstractions.CurrentUser;
using GHOST.Application.Sessions;
using GHOST.Application.Sessions.StartSession;
using GHOST.Domain.Enums;
using GHOST.API.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GHOST.API.Controllers;

[ApiController]
[Authorize(Policy = AuthorizationPolicies.StaffOrAdmin)]
[Route("api/sessions")]
public sealed class SessionsController : ControllerBase
{
    private readonly StartSessionHandler _startSessionHandler;
    private readonly SessionLifecycleHandler _lifecycleHandler;
    private readonly TransferSessionHandler _transferSessionHandler;
    private readonly ChangePlayTypeHandler _changePlayTypeHandler;
    private readonly UpdateTimeLimitHandler _updateTimeLimitHandler;
    private readonly ShiftAccess _shiftAccess;
    private readonly CancelSessionHandler _cancelSessionHandler;
    private readonly ICurrentUser _currentUser;
    private readonly SessionItemsHandler _itemsHandler;
    private readonly CarriedDrinksHandler _carriedDrinksHandler;

    public SessionsController(
        StartSessionHandler startSessionHandler,
        SessionLifecycleHandler lifecycleHandler,
        TransferSessionHandler transferSessionHandler,
        ShiftAccess shiftAccess,
        CancelSessionHandler cancelSessionHandler,
        ICurrentUser currentUser,
        SessionItemsHandler itemsHandler,
        CarriedDrinksHandler carriedDrinksHandler,
        ChangePlayTypeHandler changePlayTypeHandler,
        UpdateTimeLimitHandler updateTimeLimitHandler)
    {
        _changePlayTypeHandler = changePlayTypeHandler;
        _updateTimeLimitHandler = updateTimeLimitHandler;
        _itemsHandler = itemsHandler;
        _carriedDrinksHandler = carriedDrinksHandler;
        _cancelSessionHandler = cancelSessionHandler;
        _currentUser = currentUser;
        _shiftAccess = shiftAccess;
        _startSessionHandler = startSessionHandler;
        _lifecycleHandler = lifecycleHandler;
        _transferSessionHandler = transferSessionHandler;
    }

    public sealed record StartSessionRequest(
        Guid? ShiftId,
        Guid? DeviceId,
        PlayType? PlayType,
        Guid? SpecialCustomerId = null,
        int? TimeLimitMinutes = null);

    public sealed record CompleteSessionRequest(Guid? EndShiftId);

    public sealed record CancelSessionRequest(
        Guid? EndShiftId,
        SessionCancelReason? Reason,
        string? Details);

    public sealed record TransferSessionRequest(Guid? NewDeviceId, PlayType? PlayType);

    public sealed record ChangePlayTypeRequest(PlayType? PlayType);

public sealed record UpdateTimeLimitRequest(int? ExtraMinutes, bool MakeOpenEnded);

    [HttpPost]
    public async Task<IActionResult> Start(
        [FromBody] StartSessionRequest request,
        CancellationToken cancellationToken)
    {
        // Every member is checked before the shift check: a body that left one out is a 400 naming it, not a 403.
        if (request.ShiftId is not { } shiftId)
            return RequestField.Missing("shiftId");
        if (request.DeviceId is not { } deviceId)
            return RequestField.Missing("deviceId");
        if (request.PlayType is not { } playType)
            return RequestField.Missing("playType");

        if (!await _shiftAccess.CanOperateOnShiftAsync(shiftId, cancellationToken))
            return Forbid();

        var result = await _startSessionHandler.HandleAsync(
            new StartSessionCommand(
                shiftId,
                deviceId,
                playType,
                request.SpecialCustomerId,
                request.TimeLimitMinutes),
            cancellationToken);

        if (!result.IsSuccess)
            return BadRequest(new { error = result.Error });

        return StatusCode(
            StatusCodes.Status201Created,
            new { sessionId = result.Value });
    }

    public sealed record AddSessionItemRequest(Guid? ProductId, decimal? Quantity);

    /// <summary>
    /// The drinks a cancelled session kept (owner, 6 Dec 2026). The till lists them on its drinks-only page, so they can
    /// still be charged - and only then do they leave stock - instead of disappearing with the cancellation.
    /// </summary>
    [HttpGet("carried")]
    public async Task<IActionResult> ListCarriedDrinks(CancellationToken cancellationToken)
    {
        if (!await _shiftAccess.CanControlRunningSessionsAsync(cancellationToken))
            return Forbid();

        var result = await _carriedDrinksHandler.ListAsync(cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : BadRequest(new { error = result.Error });
    }

    [HttpGet("{sessionId:guid}/items")]
    public async Task<IActionResult> ListItems(Guid sessionId, CancellationToken cancellationToken)
    {
        if (!await _shiftAccess.CanControlRunningSessionsAsync(cancellationToken))
            return Forbid();

        var result = await _itemsHandler.ListAsync(sessionId, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : NotFound(new { error = result.Error });
    }

    [HttpPost("{sessionId:guid}/items")]
    public async Task<IActionResult> AddItem(Guid sessionId, [FromBody] AddSessionItemRequest request, CancellationToken cancellationToken)
    {
        if (!await _shiftAccess.CanControlRunningSessionsAsync(cancellationToken))
            return Forbid();

        if (_currentUser.UserId is not { } userId) return Unauthorized();
        if (request.ProductId is not { } productId) return RequestField.Missing("productId");
        if (request.Quantity is not { } quantity) return RequestField.Missing("quantity");
        var result = await _itemsHandler.AddAsync(sessionId, productId, quantity, userId, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : BadRequest(new { error = result.Error });
    }

    [HttpDelete("{sessionId:guid}/items/{itemId:guid}")]
    public async Task<IActionResult> RemoveItem(Guid sessionId, Guid itemId, CancellationToken cancellationToken)
    {
        if (!await _shiftAccess.CanControlRunningSessionsAsync(cancellationToken))
            return Forbid();

        if (_currentUser.UserId is not { } userId) return Unauthorized();
        var result = await _itemsHandler.RemoveAsync(sessionId, itemId, userId, cancellationToken);
        return result.IsSuccess ? NoContent() : BadRequest(new { error = result.Error });
    }

    [HttpPost("{sessionId:guid}/pause")]
    public async Task<IActionResult> Pause(
        Guid sessionId,
        CancellationToken cancellationToken)
    {
        if (!await _shiftAccess.CanControlRunningSessionsAsync(cancellationToken))
            return Forbid();

        var result = await _lifecycleHandler.PauseAsync(sessionId, cancellationToken);
        return result.IsSuccess
            ? Ok(result.Value)
            : BadRequest(new { error = result.Error });
    }

    [HttpPost("{sessionId:guid}/resume")]
    public async Task<IActionResult> Resume(
        Guid sessionId,
        CancellationToken cancellationToken)
    {
        if (!await _shiftAccess.CanControlRunningSessionsAsync(cancellationToken))
            return Forbid();

        var result = await _lifecycleHandler.ResumeAsync(sessionId, cancellationToken);
        return result.IsSuccess
            ? Ok(result.Value)
            : BadRequest(new { error = result.Error });
    }

    [HttpPost("{sessionId:guid}/transfer")]
    public async Task<IActionResult> Transfer(
        Guid sessionId,
        [FromBody] TransferSessionRequest request,
        CancellationToken cancellationToken)
    {
        if (request.NewDeviceId is not { } newDeviceId)
            return RequestField.Missing("newDeviceId");
        if (request.PlayType is not { } playType)
            return RequestField.Missing("playType");

        if (!await _shiftAccess.CanControlRunningSessionsAsync(cancellationToken))
            return Forbid();

        var result = await _transferSessionHandler.HandleAsync(
            new TransferSessionCommand(sessionId, newDeviceId, playType),
            cancellationToken);

        return result.IsSuccess
            ? Ok(result.Value)
            : BadRequest(new { error = result.Error });
    }

    /// <summary>Play to movie (or back) on the same device. Each part is billed at its own rate.</summary>
    [HttpPost("{sessionId:guid}/play-type")]
    public async Task<IActionResult> ChangePlayType(
        Guid sessionId,
        [FromBody] ChangePlayTypeRequest request,
        CancellationToken cancellationToken)
    {
        if (request.PlayType is not { } playType)
            return RequestField.Missing("playType");

        if (!await _shiftAccess.CanControlRunningSessionsAsync(cancellationToken))
            return Forbid();

        var result = await _changePlayTypeHandler.HandleAsync(new ChangePlayTypeCommand(sessionId, playType), cancellationToken);

        return result.IsSuccess
            ? Ok(result.Value)
            : BadRequest(new { error = result.Error });
    }

    /// <summary>The at-limit choice: add fixed extra time or switch to open-ended. Ending stays the complete flow.</summary>
    [HttpPost("{sessionId:guid}/time-limit")]
    public async Task<IActionResult> UpdateTimeLimit(
        Guid sessionId,
        [FromBody] UpdateTimeLimitRequest request,
        CancellationToken cancellationToken)
    {
        if (!await _shiftAccess.CanControlRunningSessionsAsync(cancellationToken))
            return Forbid();

        var result = await _updateTimeLimitHandler.HandleAsync(
            new UpdateTimeLimitCommand(sessionId, request.ExtraMinutes, request.MakeOpenEnded),
            cancellationToken);

        return result.IsSuccess
            ? Ok(new { timeLimitMinutes = result.Value })
            : BadRequest(new { error = result.Error });
    }

    [HttpPost("{sessionId:guid}/complete")]
    public async Task<IActionResult> Complete(
        Guid sessionId,
        [FromBody] CompleteSessionRequest request,
        CancellationToken cancellationToken)
    {
        if (request.EndShiftId is not { } endShiftId)
            return RequestField.Missing("endShiftId");

        if (!await _shiftAccess.CanOperateOnShiftAsync(endShiftId, cancellationToken))
            return Forbid();

        var result = await _lifecycleHandler.CompleteAsync(
            sessionId, endShiftId, cancellationToken);

        return result.IsSuccess
            ? Ok(result.Value)
            : BadRequest(new { error = result.Error });
    }

    /// <summary>
    /// Free cancellation inside the configured window (any operator); after it the session can
    /// only be voided by an Admin with a written reason (SRS BD-03).
    /// </summary>
    [HttpPost("{sessionId:guid}/cancel")]
    public async Task<IActionResult> Cancel(
        Guid sessionId,
        [FromBody] CancelSessionRequest request,
        CancellationToken cancellationToken)
    {
        var actorId = _currentUser.UserId;
        if (actorId is null)
            return Unauthorized();

        if (request.EndShiftId is not { } endShiftId)
            return RequestField.Missing("endShiftId");
        if (request.Reason is not { } reason)
            return RequestField.Missing("reason");

        if (!await _shiftAccess.CanOperateOnShiftAsync(endShiftId, cancellationToken))
            return Forbid();

        var result = await _cancelSessionHandler.HandleAsync(
            new CancelSessionCommand(
                sessionId,
                endShiftId,
                actorId.Value,
                _currentUser.IsAdmin,
                reason,
                request.Details),
            cancellationToken);

        return result.IsSuccess
            ? Ok(result.Value)
            : BadRequest(new { error = result.Error });
    }
}
