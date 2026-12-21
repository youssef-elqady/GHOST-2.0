using GHOST.API.Contracts;
using GHOST.API.Security;
using GHOST.Application.Abstractions.CurrentUser;
using GHOST.Application.Debts;
using GHOST.Domain.Common;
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
    /// The person the cashier names, and only him. No name is not an empty answer but a missing one: the list of everyone who
    /// owes is the Admin's register at /api/debts, and a cashier never reads it (owner, 4 Dec 2026). A search made only of the
    /// marks folding drops, or carrying a character a LIKE pattern reads as an instruction, is no name either, and is refused
    /// the same way rather than answered with an empty list.
    /// A name that fits more than one person answers with their names and no figures at all, so the cashier picks the person
    /// first; a name that fits one person answers with that person's balance alone (owner, 20 Dec 2026).
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> List([FromQuery] string? search, CancellationToken ct)
    {
        var folded = NameNormalizer.Fold(search);
        if (folded.Length == 0 || folded.IndexOfAny(StaffDebtsHandler.Wildcards) >= 0)
            return BadRequest(new { error = "search is required: a cashier reads the debt of the person he names, not the register." });

        var rows = (await _handler.ListAsync(search, ct)).Items;
        // More people who owe than one answer may carry: ask for the full name instead of dropping the ones past the cut.
        if (rows.Count > StaffDebtsHandler.MaxNameMatches)
            return BadRequest(new { error = $"That name matches more than {StaffDebtsHandler.MaxNameMatches} people who still owe. Type the full name." });

        // Several people answer to that name: their names are the whole answer, and no balance is sent before the cashier has
        // said which of them he means.
        if (rows.Count > 1)
            return Ok(new { needsChoice = true, items = rows.Select(r => new { r.CustomerId, r.CustomerName }) });

        return Ok(new { needsChoice = false, items = rows.Select(r => new { r.CustomerId, r.CustomerName, r.Remaining }) });
    }

    /// <summary>
    /// The balance of the person the cashier picked from the names the search answered with, and only that: who, and what is
    /// left. A person with nothing left to pay has no open debt, which is a 404 here and an empty row on the search.
    /// </summary>
    [HttpGet("{customerId:guid}")]
    public async Task<IActionResult> Person(Guid customerId, CancellationToken ct)
    {
        var person = await _handler.GetAsync(customerId, ct);
        return person is null
            ? NotFound(new { error = "That person has no open debt." })
            : Ok(person);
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
