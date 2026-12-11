using GHOST.API.Contracts;
using GHOST.API.Security;
using GHOST.Application.Abstractions.CurrentUser;
using GHOST.Application.Cash;
using GHOST.Application.Payables;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GHOST.API.Controllers;

/// <summary>
/// What the venue owes the admin for the expenses he paid from his own pocket, and the repayments against them (design 3,
/// approved 11 Dec 2026). Admin only: this is his own money, and the page that repays it moves the treasury.
/// </summary>
[ApiController]
[Authorize(Policy = AuthorizationPolicies.AdminOnly)]
[Route("api/admin-payables")]
public sealed class AdminPayablesController : ControllerBase
{
    private readonly AdminPayablesHandler _handler;
    private readonly IAdminPayableQueries _queries;
    private readonly TreasuryHandler _treasury;
    private readonly ICurrentUser _currentUser;

    public AdminPayablesController(
        AdminPayablesHandler handler,
        IAdminPayableQueries queries,
        TreasuryHandler treasury,
        ICurrentUser currentUser)
    {
        _handler = handler;
        _queries = queries;
        _treasury = treasury;
        _currentUser = currentUser;
    }

    public sealed record SettlePayableRequest(decimal? Amount, string? Note, string? IdempotencyKey);

    [HttpGet]
    public async Task<IActionResult> List(
        [FromQuery] DateTimeOffset? from,
        [FromQuery] DateTimeOffset? to,
        CancellationToken cancellationToken)
    {
        if (from is { } start && to is { } end && end <= start)
            return BadRequest(new { error = "The end of the range must be after its start." });

        var page = await _queries.GetAsync(from, to, cancellationToken);
        // The treasury figure rides along so the screen can say what is actually available before he types an amount;
        // the server still guards the repayment itself.
        var pool = await _treasury.GetPoolAsync(cancellationToken);
        return Ok(new
        {
            page.Items,
            page.Settlements,
            page.People,
            page.TotalPaid,
            page.TotalSettled,
            page.TotalRemaining,
            treasuryPool = pool.IsSuccess ? pool.Value!.PoolTotal : 0m,
            treasuryBlocked = pool.IsSuccess ? null : pool.Error
        });
    }

    [HttpPost("{id:guid}/settle")]
    public async Task<IActionResult> Settle(Guid id, [FromBody] SettlePayableRequest request, CancellationToken cancellationToken)
    {
        if (_currentUser.UserId is not { } actorId)
            return Unauthorized();

        if (request.Amount is not { } amount)
            return RequestField.Missing("amount");

        var result = await _handler.SettleAsync(
            new SettleAdminPayableCommand(actorId, id, amount, request.Note, request.IdempotencyKey),
            cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : BadRequest(new { error = result.Error });
    }
}
