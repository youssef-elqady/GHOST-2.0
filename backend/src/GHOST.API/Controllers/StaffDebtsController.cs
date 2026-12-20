using GHOST.API.Contracts;
using GHOST.API.Security;
using GHOST.Application.Abstractions.CurrentUser;
using GHOST.Application.Debts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GHOST.API.Controllers;

/// <summary>Debts as staff see them: name and remaining only, no history, no drawer figures. Settled customers are not listed.</summary>
[ApiController]
[Authorize(Policy = AuthorizationPolicies.StaffOrAdmin)]
[Route("api/staff/debts")]
public sealed class StaffDebtsController : ControllerBase
{
    private readonly StaffDebtsHandler _handler;
    private readonly ICurrentUser _currentUser;

    public StaffDebtsController(StaffDebtsHandler handler, ICurrentUser currentUser)
    {
        _handler = handler;
        _currentUser = currentUser;
    }

    public sealed record RecordPaymentRequest(decimal? Amount, string? Note, string? IdempotencyKey);

    /// <summary>
    /// The debt of the person the cashier names, and only that. No name is not an empty answer but a missing one: the list of
    /// everyone who owes is the Admin's register at /api/debts, and a cashier never reads it (owner, 4 Dec 2026).
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> List([FromQuery] string? search, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(search))
            return BadRequest(new { error = "search is required: a cashier reads the debt of the person he names, not the register." });
        return Ok(await _handler.ListAsync(search, ct));
    }

    [HttpPost("{customerId:guid}/payments")]
    public async Task<IActionResult> RecordPayment(Guid customerId, [FromBody] RecordPaymentRequest request, CancellationToken ct)
    {
        if (_currentUser.UserId is not { } userId)
            return Unauthorized();
        if (request.Amount is not { } amount)
            return RequestField.Missing("amount");
        var result = await _handler.RecordPaymentAsync(new RecordStaffDebtPaymentCommand(customerId, amount, userId, request.Note, request.IdempotencyKey), ct);
        return result.IsSuccess ? StatusCode(StatusCodes.Status201Created, result.Value) : BadRequest(new { error = result.Error });
    }
}
