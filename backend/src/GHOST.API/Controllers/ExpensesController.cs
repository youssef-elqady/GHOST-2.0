using GHOST.API.Contracts;
using GHOST.API.Security;
using GHOST.Application.Abstractions.CurrentUser;
using GHOST.Application.Expenses;
using GHOST.Domain.Enums;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using GHOST.Domain.Common;

namespace GHOST.API.Controllers;

/// <summary>
/// Expenses under a named heading (salaries, rent, utilities, maintenance, supplies or a heading the admin types) and the
/// monthly salary of each staff member. Admin only: this is the shop's money, not the counter's.
/// </summary>
[ApiController]
[Authorize(Policy = AuthorizationPolicies.AdminOnly)]
[Route("api/expenses")]
public sealed class ExpensesController : ControllerBase
{
    private readonly ExpensesHandler _handler;
    private readonly IExpenseQueries _queries;
    private readonly ICurrentUser _currentUser;

    public ExpensesController(ExpensesHandler handler, IExpenseQueries queries, ICurrentUser currentUser)
    {
        _handler = handler;
        _queries = queries;
        _currentUser = currentUser;
    }

    public sealed record RecordExpenseRequest(
        string Category,
        decimal? Amount,
        DateTimeOffset? PaidAt,
        MoneySource? Source,
        Guid? StaffUserId,
        string? Note,
        string? IdempotencyKey,
        int CoveredMonths = 1,
        bool? OverApprovedAcknowledged = null,
        string? SalaryMonth = null);

    public sealed record ReverseExpenseRequest(string? Reason);

    /// <summary>The salary month a payment settles, as yyyy-MM. Null when the caller left it out.</summary>
    private static DateOnly? SalaryMonthOf(string? month)
        => string.IsNullOrWhiteSpace(month) || !DateOnly.TryParseExact(month.Trim() + "-01", "yyyy-MM-dd", out var parsed)
            ? null
            : parsed;

    [HttpGet]
    public async Task<IActionResult> List(
        [FromQuery] DateTimeOffset? from,
        [FromQuery] DateTimeOffset? to,
        CancellationToken cancellationToken)
    {
        var end = to ?? GhostClock.UtcNow;
        var start = from ?? new DateTimeOffset(end.Year, end.Month, 1, 0, 0, 0, end.Offset);
        if (end <= start)
            return BadRequest(new { error = "The end of the range must be after its start." });

        return Ok(await _queries.ListAsync(start, end, cancellationToken));
    }

    [HttpGet("categories")]
    public async Task<IActionResult> Categories(CancellationToken cancellationToken)
        => Ok(await _queries.GetCategoriesAsync(cancellationToken));

    [HttpPost]
    public async Task<IActionResult> Record([FromBody] RecordExpenseRequest request, CancellationToken cancellationToken)
    {
        if (_currentUser.UserId is not { } actorId)
            return Unauthorized();

        if (request.Amount is not { } amount)
            return RequestField.Missing("amount");
        // Where the money came from decides whether the drawer moves at all, and 0 is not one of the three answers:
        // an omitted source used to record an expense that no drawer and no treasury had paid.
        if (request.Source is not { } source)
            return RequestField.Missing("source");
        // Owner, 16 Dec 2026 (the final financial rules for the tests): an ordinary expense leaves the open shift's
        // drawer, or the admin pays it from his own pocket as a payable owed to him. The treasury is no longer a source
        // for an expense - the picker offered it as «من الخزنة المحصّلة», and he recorded that as a Known Product Gap
        // that blocks financial acceptance. Refused here, at the endpoint every new expense arrives on, before anything
        // is read or written. The handler keeps the treasury settlement for the rows written before this rule and for
        // reversing them, so history still reads and reverses exactly as it did.
        if (!ExpenseSourcePolicy.IsAllowed(source))
            return BadRequest(new { error = ExpenseSourcePolicy.TreasuryRefused, code = ExpenseSourcePolicy.TreasuryRefusedCode });

        var result = await _handler.RecordAsync(
            new RecordExpenseEntryCommand(
                actorId,
                request.Category,
                amount,
                request.PaidAt ?? GhostClock.UtcNow,
                source,
                request.StaffUserId,
                request.Note,
                request.IdempotencyKey,
                request.CoveredMonths,
                request.OverApprovedAcknowledged == true,
                SalaryMonthOf(request.SalaryMonth)),
            cancellationToken);

        if (result.IsSuccess)
            return StatusCode(StatusCodes.Status201Created, result.Value);
        // A caller that skipped the confirmation gets a code it can act on, not just a sentence: the screen opens the
        // warning with the numbers it already holds and resends with the flag.
        if (result.Error == SalaryPayPolicy.OverApprovedMessage)
            return BadRequest(new { error = result.Error, code = "SalaryOverApproved" });
        return BadRequest(new { error = result.Error });
    }

    [HttpPost("{id:guid}/reverse")]
    public async Task<IActionResult> Reverse(Guid id, [FromBody] ReverseExpenseRequest request, CancellationToken cancellationToken)
    {
        if (_currentUser.UserId is not { } actorId)
            return Unauthorized();

        var result = await _handler.ReverseAsync(new ReverseExpenseEntryCommand(actorId, id, request.Reason), cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : BadRequest(new { error = result.Error });
    }
}
