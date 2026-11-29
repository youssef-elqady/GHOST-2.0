using GHOST.API.Security;
using GHOST.Application.Abstractions.CurrentUser;
using GHOST.Application.Consumption;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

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
    private readonly ICurrentUser _currentUser;

    public StaffConsumptionsController(StaffConsumptionHandler handler, ICurrentUser currentUser)
    {
        _handler = handler;
        _currentUser = currentUser;
    }

    public sealed record RecordConsumptionRequest(Guid ProductId, decimal Quantity, Guid? StaffUserId, string? Note);

    public sealed record ReverseConsumptionRequest(string? Reason);

    [HttpPost]
    public async Task<IActionResult> Record([FromBody] RecordConsumptionRequest request, CancellationToken cancellationToken)
    {
        if (_currentUser.UserId is not { } actorId)
            return Unauthorized();

        // Staff can only charge themselves; the admin can charge anyone.
        var staffUserId = _currentUser.IsAdmin ? request.StaffUserId ?? actorId : actorId;

        var result = await _handler.RecordAsync(
            new RecordConsumptionCommand(actorId, staffUserId, request.ProductId, request.Quantity, null, request.Note),
            cancellationToken);

        return result.IsSuccess
            ? StatusCode(StatusCodes.Status201Created, result.Value)
            : BadRequest(new { error = result.Error });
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
