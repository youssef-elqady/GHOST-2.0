using GHOST.API.Security;
using GHOST.Application.Abstractions.CurrentUser;
using GHOST.Application.Consumption;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using GHOST.Domain.Common;

namespace GHOST.API.Controllers;

/// <summary>
/// What staff take for themselves (a drink, a snack). Staff record it on themselves during their shift; Admin can record for
/// anyone, sees everything and reverses a mistake. The amount is charged to the person at their staff price.
/// </summary>
[ApiController]
[Authorize(Policy = AuthorizationPolicies.StaffOrAdmin)]
[Route("api/staff-consumptions")]
public sealed class StaffConsumptionsController : ControllerBase
{
    private readonly StaffConsumptionHandler _handler;
    private readonly GHOST.Application.Expenses.IExpenseQueries _queries;
    private readonly ICurrentUser _currentUser;

    public StaffConsumptionsController(StaffConsumptionHandler handler, GHOST.Application.Expenses.IExpenseQueries queries, ICurrentUser currentUser)
    {
        _handler = handler;
        _queries = queries;
        _currentUser = currentUser;
    }

    public sealed record RecordConsumptionRequest(Guid ProductId, decimal Quantity, Guid? StaffUserId, string? Note, string? IdempotencyKey = null);

    public sealed record ReverseConsumptionRequest(string? Reason);

    [HttpPost]
    public async Task<IActionResult> Record([FromBody] RecordConsumptionRequest request, CancellationToken cancellationToken)
    {
        if (_currentUser.UserId is not { } actorId)
            return Unauthorized();

        // Staff can only charge themselves; the admin can charge anyone.
        var staffUserId = _currentUser.IsAdmin ? request.StaffUserId ?? actorId : actorId;

        var result = await _handler.RecordAsync(
            new RecordConsumptionCommand(actorId, staffUserId, request.ProductId, request.Quantity, null, request.Note, request.IdempotencyKey),
            cancellationToken);

        // The shop's cost is for the Admin only.
        return result.IsSuccess
            ? StatusCode(StatusCodes.Status201Created, _currentUser.IsAdmin ? result.Value : result.Value! with { Cost = 0m })
            : BadRequest(new { error = result.Error });
    }

    /// <summary>Admin sees everyone; staff see only what is charged to them.</summary>
    [HttpGet]
    public async Task<IActionResult> List([FromQuery] DateTimeOffset? from, [FromQuery] DateTimeOffset? to, CancellationToken cancellationToken)
    {
        if (_currentUser.UserId is not { } actorId)
            return Unauthorized();

        var end = to ?? GhostClock.UtcNow;
        var start = from ?? new DateTimeOffset(end.Year, end.Month, 1, 0, 0, 0, end.Offset);
        if (end <= start)
            return BadRequest(new { error = "The end of the range must be after its start." });

        var page = await _queries.GetConsumptionsAsync(start, end, _currentUser.IsAdmin ? null : actorId, cancellationToken);
        // The shop's cost is for the Admin only: staff get the same list with the cost blanked.
        if (!_currentUser.IsAdmin)
            page = new GHOST.Application.Expenses.ConsumptionPage(page.Items.Select(i => i with { Cost = 0m }).ToList(), page.Total, 0m);
        return Ok(page);
    }

    [HttpPost("{id:guid}/reverse")]
    [Authorize(Policy = AuthorizationPolicies.AdminOnly)]
    public async Task<IActionResult> Reverse(Guid id, [FromBody] ReverseConsumptionRequest request, CancellationToken cancellationToken)
    {
        if (_currentUser.UserId is not { } actorId)
            return Unauthorized();

        var result = await _handler.ReverseAsync(new ReverseConsumptionCommand(actorId, id, request.Reason), cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : BadRequest(new { error = result.Error });
    }
}
