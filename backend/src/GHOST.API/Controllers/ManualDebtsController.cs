using GHOST.API.Contracts;
using GHOST.API.Security;
using GHOST.Application.Abstractions.CurrentUser;
using GHOST.Application.Debts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GHOST.API.Controllers;

/// <summary>Debts the Admin writes on any person by name, and their settlement. Admin only.</summary>
[ApiController]
[Authorize(Policy = AuthorizationPolicies.AdminOnly)]
[Route("api/manual-debts")]
public sealed class ManualDebtsController : ControllerBase
{
    private readonly ManualDebtsHandler _handler;
    private readonly ICurrentUser _currentUser;

    public ManualDebtsController(ManualDebtsHandler handler, ICurrentUser currentUser)
    {
        _handler = handler;
        _currentUser = currentUser;
    }

    public sealed record RecordRequest(string DebtorName, Guid? CustomerId, Guid? WorkerId, decimal? Amount, string? Reason, string? IdempotencyKey);
    public sealed record SettleRequest(decimal? Amount, string? Note, string? IdempotencyKey);
    public sealed record ReverseRequest(string? Reason);

    /// <summary>
    /// Everything one person took, in one screen: each line with what it was, the day and the shift, and what was paid.
    /// The owner's children are not staff, so this is their record (11 Dec 2026).
    /// </summary>
    [HttpGet("people/{customerId:guid}")]
    public async Task<IActionResult> PersonDetail(Guid customerId, CancellationToken ct)
    {
        var result = await _handler.GetPersonDetailAsync(customerId, ct);
        return result.IsSuccess ? Ok(result.Value) : BadRequest(new { error = result.Error });
    }

    [HttpGet]
    public async Task<IActionResult> List([FromQuery] bool includeHidden, CancellationToken ct)
    {
        var result = await _handler.ListAsync(includeHidden, ct);
        return result.IsSuccess ? Ok(result.Value) : BadRequest(new { error = result.Error });
    }

    [HttpPost]
    public async Task<IActionResult> Record([FromBody] RecordRequest request, CancellationToken ct)
    {
        if (_currentUser.UserId is not { } actorId) return Unauthorized();
        if (request.Amount is not { } amount) return RequestField.Missing("amount");
        var result = await _handler.RecordAsync(
            new RecordManualDebtCommand(request.DebtorName, request.CustomerId, request.WorkerId, amount, request.Reason, actorId, request.IdempotencyKey), ct);
        return result.IsSuccess ? StatusCode(StatusCodes.Status201Created, result.Value) : BadRequest(new { error = result.Error });
    }

    [HttpPost("{id:guid}/settle")]
    public async Task<IActionResult> Settle(Guid id, [FromBody] SettleRequest request, CancellationToken ct)
    {
        if (_currentUser.UserId is not { } actorId) return Unauthorized();
        if (request.Amount is not { } amount) return RequestField.Missing("amount");
        var result = await _handler.SettleAsync(new SettleManualDebtCommand(id, amount, actorId, request.Note, request.IdempotencyKey), ct);
        return result.IsSuccess ? Ok(result.Value) : BadRequest(new { error = result.Error });
    }

    [HttpPost("{id:guid}/reverse")]
    public async Task<IActionResult> Reverse(Guid id, [FromBody] ReverseRequest request, CancellationToken ct)
    {
        if (_currentUser.UserId is not { } actorId) return Unauthorized();
        var result = await _handler.ReverseAsync(id, actorId, request.Reason, ct);
        return result.IsSuccess ? Ok(result.Value) : BadRequest(new { error = result.Error });
    }

    [HttpPost("{id:guid}/hide")]
    public async Task<IActionResult> Hide(Guid id, CancellationToken ct)
    {
        if (_currentUser.UserId is not { } actorId) return Unauthorized();
        var result = await _handler.HideAsync(id, actorId, ct);
        return result.IsSuccess ? Ok(result.Value) : BadRequest(new { error = result.Error });
    }
}
