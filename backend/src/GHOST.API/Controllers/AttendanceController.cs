using GHOST.Domain.Common;
using GHOST.API.Security;
using GHOST.Application.Reads;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GHOST.API.Controllers;

/// <summary>
/// Admin-only attendance and shift timeline. Read only: it reports what the audit trail already recorded
/// (logins, logouts, shift opens and closes, sales, and every other change) for a day or a range of days.
/// </summary>
[ApiController]
[Authorize(Policy = AuthorizationPolicies.AdminOnly)]
[Route("api/attendance")]
public sealed class AttendanceController : ControllerBase
{
    public const int DefaultPageSize = 50;
    public const int MaxPageSize = 200;
    public const int MaxRangeDays = 62;

    private readonly IAttendanceQueries _queries;

    public AttendanceController(IAttendanceQueries queries) => _queries = queries;

    /// <summary>Audit events in the range, newest first. kind: all, auth, shift, sale or change.</summary>
    [HttpGet("timeline")]
    public async Task<IActionResult> Timeline(
        [FromQuery] DateTimeOffset? from,
        [FromQuery] DateTimeOffset? to,
        [FromQuery] Guid? staffUserId,
        [FromQuery] string? kind,
        [FromQuery] int? page,
        [FromQuery] int? pageSize,
        CancellationToken cancellationToken)
    {
        if (!TryRange(from, to, out var start, out var end, out var error))
            return BadRequest(new { error });

        if (!AttendanceKinds.TryParse(kind, out var parsedKind))
            return BadRequest(new { error = "kind must be one of: all, auth, shift, sale, change." });

        var size = Math.Clamp(pageSize ?? DefaultPageSize, 1, MaxPageSize);
        var pageNumber = Math.Max(page ?? 1, 1);

        return Ok(await _queries.ListEventsAsync(
            new AttendanceFilter(start, end, staffUserId, parsedKind), pageNumber, size, cancellationToken));
    }

    /// <summary>Per staff totals for the range: logins, logouts, shifts, invoices, refunds, cash difference.</summary>
    [HttpGet("staff")]
    public async Task<IActionResult> Staff(
        [FromQuery] DateTimeOffset? from,
        [FromQuery] DateTimeOffset? to,
        CancellationToken cancellationToken)
    {
        if (!TryRange(from, to, out var start, out var end, out var error))
            return BadRequest(new { error });

        return Ok(await _queries.GetStaffSummaryAsync(start, end, cancellationToken));
    }

    /// <summary>Per shift totals for the range: who opened it, when it closed, and what was billed on it.</summary>
    [HttpGet("shifts")]
    public async Task<IActionResult> Shifts(
        [FromQuery] DateTimeOffset? from,
        [FromQuery] DateTimeOffset? to,
        [FromQuery] Guid? staffUserId,
        CancellationToken cancellationToken)
    {
        if (!TryRange(from, to, out var start, out var end, out var error))
            return BadRequest(new { error });

        return Ok(await _queries.GetShiftSummaryAsync(start, end, staffUserId, cancellationToken));
    }

    /// <summary>Half-open [from, to). Defaults to the last day; a range is capped so no request scans a whole history.</summary>
    private static bool TryRange(
        DateTimeOffset? from, DateTimeOffset? to, out DateTimeOffset start, out DateTimeOffset end, out string? error)
    {
        end = to ?? GhostClock.UtcNow;
        start = from ?? end.AddDays(-1);
        error = null;

        if (start >= end)
            error = "'from' must be before 'to'.";
        else if (end - start > TimeSpan.FromDays(MaxRangeDays))
            error = $"The range cannot exceed {MaxRangeDays} days.";

        return error is null;
    }
}
