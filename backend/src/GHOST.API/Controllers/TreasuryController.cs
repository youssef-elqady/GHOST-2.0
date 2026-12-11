using GHOST.API.Contracts;
using GHOST.API.Security;
using GHOST.Application.Abstractions.CurrentUser;
using GHOST.Application.Cash;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GHOST.API.Controllers;

/// <summary>The venue's one treasury and the owner's collections from it. Admin only: staff never see these amounts.</summary>
[ApiController]
[Authorize(Policy = AuthorizationPolicies.AdminOnly)]
[Route("api/treasury")]
public sealed class TreasuryController : ControllerBase
{
    private readonly TreasuryHandler _handler;
    private readonly ICurrentUser _currentUser;

    public TreasuryController(TreasuryHandler handler, ICurrentUser currentUser)
    {
        _handler = handler;
        _currentUser = currentUser;
    }

    public sealed record CollectRequest(decimal? Amount, string? Reason, string? IdempotencyKey);

    /// <summary>The reason the money moved, from the owner's fixed list: 1 = a debt collected, 2 = a refund paid back.</summary>
    public sealed record CashInRequest(decimal? Amount, int? Purpose, string? IdempotencyKey);

    /// <summary>What the owner can collect right now.</summary>
    [HttpGet("pool")]
    public async Task<IActionResult> Pool(CancellationToken cancellationToken)
    {
        var result = await _handler.GetPoolAsync(cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : BadRequest(new { error = result.Error });
    }

    /// <summary>
    /// Cash the Admin brings into the treasury with no shift open. The reason is from his fixed list, never free text.
    /// A refund (2) is recorded by the refund itself, against the invoice it pays back, so this endpoint takes a debt
    /// collected (1) only - money leaving the treasury always has something it is paying back.
    /// </summary>
    [HttpPost("cash-in")]
    public async Task<IActionResult> CashIn([FromBody] CashInRequest request, CancellationToken cancellationToken)
    {
        if (_currentUser.UserId is not { } actorId) return Unauthorized();

        if (request.Amount is not { } amount)
            return RequestField.Missing("amount");
        if (request.Purpose is not { } purpose)
            return RequestField.Missing("purpose");
        if (purpose != (int)GHOST.Domain.Entities.TreasuryCashPurpose.DebtCollection)
            return BadRequest(new { error = "Only a collected debt can be entered here. A refund is recorded from the invoice it pays back." });

        var result = await _handler.RecordCashInAsync(
            new RecordTreasuryCashInCommand(actorId, amount, GHOST.Domain.Entities.TreasuryCashPurpose.DebtCollection, null, request.IdempotencyKey),
            cancellationToken);
        return result.IsSuccess
            ? StatusCode(StatusCodes.Status201Created, result.Value)
            : BadRequest(new { error = result.Error });
    }

    [HttpPost("collect")]
    public async Task<IActionResult> Collect([FromBody] CollectRequest request, CancellationToken cancellationToken)
    {
        var actorId = _currentUser.UserId;
        if (actorId is null) return Unauthorized();

        if (request.Amount is not { } amount)
            return RequestField.Missing("amount");

        var result = await _handler.CollectAsync(
            new CollectFromTreasuryCommand(actorId.Value, amount, request.Reason, request.IdempotencyKey),
            cancellationToken);
        return result.IsSuccess
            ? StatusCode(StatusCodes.Status201Created, result.Value)
            : BadRequest(new { error = result.Error });
    }
}
