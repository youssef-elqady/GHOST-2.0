using GHOST.API.Contracts;
using GHOST.API.Security;
using GHOST.Application.Abstractions.CurrentUser;
using GHOST.Application.Expenses;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GHOST.API.Controllers;

/// <summary>The monthly salary of each staff member and what has been paid or advanced against it. Admin only.</summary>
[ApiController]
[Authorize(Policy = AuthorizationPolicies.AdminOnly)]
[Route("api/salaries")]
public sealed class SalariesController : ControllerBase
{
    private readonly ExpensesHandler _handler;
    private readonly IExpenseQueries _queries;
    private readonly ICurrentUser _currentUser;

    public SalariesController(ExpensesHandler handler, IExpenseQueries queries, ICurrentUser currentUser)
    {
        _handler = handler;
        _queries = queries;
        _currentUser = currentUser;
    }

    /// <summary>A monthly salary, and the date it starts from. Both are optional to the binder, so the endpoint can say
    /// which one a body left out instead of recording a salary of zero.</summary>
    /// <summary>A month as yyyy-MM for the approved amount of that month. When it is given the amount belongs to that
    /// month alone; when it is left out the standing salary term is written, exactly as before.</summary>
    public sealed record SetSalaryRequest(decimal? MonthlyAmount, DateOnly? EffectiveFrom, string? Month);

    /// <summary>A month as yyyy-MM; today's month when omitted.</summary>
    [HttpGet]
    public async Task<IActionResult> List([FromQuery] string? month, CancellationToken cancellationToken)
    {
        var today = GHOST.Application.Common.VenueClock.Today(GHOST.Domain.Common.GhostClock.UtcNow);
        var wanted = today;
        if (!string.IsNullOrWhiteSpace(month))
        {
            if (!DateOnly.TryParseExact(month.Trim() + "-01", "yyyy-MM-dd", out var parsed))
                return BadRequest(new { error = "The month must be written as yyyy-MM." });
            wanted = parsed;
        }

        return Ok(await _queries.GetSalariesAsync(wanted, cancellationToken));
    }

    /// <summary>The record of one person's months, newest first: month, days, approved, paid, remaining.</summary>
    [HttpGet("record")]
    public async Task<IActionResult> Record([FromQuery] Guid staffUserId, [FromQuery] string? upto, [FromQuery] int? months, CancellationToken cancellationToken)
    {
        if (staffUserId == Guid.Empty)
            return RequestField.Missing("staffUserId");

        var today = GHOST.Application.Common.VenueClock.Today(GHOST.Domain.Common.GhostClock.UtcNow);
        var last = today;
        if (!string.IsNullOrWhiteSpace(upto))
        {
            if (!DateOnly.TryParseExact(upto.Trim() + "-01", "yyyy-MM-dd", out var parsed))
                return BadRequest(new { error = "The month must be written as yyyy-MM." });
            last = parsed;
        }

        return Ok(await _queries.GetSalaryRecordAsync(staffUserId, last, months ?? 6, cancellationToken));
    }

    [HttpPut("{staffUserId:guid}")]
    public async Task<IActionResult> Set(Guid staffUserId, [FromBody] SetSalaryRequest? request, CancellationToken cancellationToken)
    {
        if (_currentUser.UserId is not { } actorId)
            return Unauthorized();

        if (request is null)
            return RequestField.Missing("monthlyAmount");
        if (staffUserId == Guid.Empty)
            return RequestField.Missing("staffUserId");
        // Zero is a real salary (a person kept on the books without pay), so only the absence of the member is refused here.
        if (request.MonthlyAmount is not { } monthly)
            return RequestField.Missing("monthlyAmount");

        DateOnly? month = null;
        if (!string.IsNullOrWhiteSpace(request.Month))
        {
            if (!DateOnly.TryParseExact(request.Month.Trim() + "-01", "yyyy-MM-dd", out var parsedMonth))
                return BadRequest(new { error = "The month must be written as yyyy-MM." });
            month = parsedMonth;
        }

        var result = await _handler.SetSalaryAsync(
            new SetSalaryCommand(actorId, staffUserId, monthly, request.EffectiveFrom ?? GHOST.Application.Common.VenueClock.Today(GHOST.Domain.Common.GhostClock.UtcNow), month),
            cancellationToken);

        return result.IsSuccess ? Ok(new { id = result.Value }) : BadRequest(new { error = result.Error });
    }
}
