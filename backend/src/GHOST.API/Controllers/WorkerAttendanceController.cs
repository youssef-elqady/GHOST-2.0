using GHOST.API.Contracts;
using GHOST.API.Security;
using GHOST.Application.Abstractions.CurrentUser;
using GHOST.Application.Workers;
using GHOST.Domain.Common;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GHOST.API.Controllers;

/// <summary>
/// Attendance on a fixed day rate (owner, 4 Dec 2026). Staff and the admin see the day's card and answer it. The card is
/// pinned on the screen while a shift is open and stays until every day-rate worker is answered. Changing a rate is admin
/// only, because that is what touches the money. The audit timeline keeps its own controller under /api/attendance.
/// </summary>
[ApiController]
[Route("api/worker-attendance")]
public sealed class WorkerAttendanceController : ControllerBase
{
    private readonly AttendanceHandler _handler;
    private readonly ICurrentUser _currentUser;

    public WorkerAttendanceController(AttendanceHandler handler, ICurrentUser currentUser)
    {
        _handler = handler;
        _currentUser = currentUser;
    }

    public sealed record AnswerRequest(string? Status, string? Day = null);
    public sealed record MoveRequest(string? FromDay, string? ToDay, string? Reason);

    /// <summary>The card for the venue day: every day-rate worker with present, absent or not answered yet.</summary>
    [HttpGet("day")]
    [Authorize(Policy = AuthorizationPolicies.StaffOrAdmin)]
    public async Task<IActionResult> Day([FromQuery] string? day, CancellationToken ct)
    {
        if (day is not null && !_currentUser.IsAdmin) return Forbid();
        var result = day is null ? await _handler.DayAsync(GhostClock.UtcNow, ct) : await _handler.DayForAdminAsync(day, GhostClock.UtcNow, ct);
        return result.IsSuccess ? Ok(result.Value) : BadRequest(new { error = result.Error });
    }

    /// <summary>حاضر or مجاش for one worker. Staff answer the current venue day; the admin may also fill in an earlier one.</summary>
    [HttpPost("{workerId:guid}")]
    [Authorize(Policy = AuthorizationPolicies.StaffOrAdmin)]
    public async Task<IActionResult> Answer(Guid workerId, [FromBody] AnswerRequest? request, CancellationToken ct)
    {
        if (_currentUser.UserId is not { } userId) return Unauthorized();
        if (workerId == Guid.Empty) return RequestField.Missing("workerId");
        if (request is null || string.IsNullOrWhiteSpace(request.Status)) return RequestField.Missing("status");
        var result = await _handler.AnswerAsync(new AnswerAttendanceCommand(workerId, request.Status, request.Day), userId, _currentUser.IsAdmin, GhostClock.UtcNow, ct);
        return result.IsSuccess ? Ok(result.Value) : BadRequest(new { error = result.Error });
    }

    /// <summary>
    /// Admin only. The day rate in force per person, read apart from the card the cashier fetches: the card carries no
    /// wage, and the Admin's own attendance table gets its rate from here (owner, 20 Dec 2026).
    /// </summary>
    [HttpGet("rates")]
    [Authorize(Policy = AuthorizationPolicies.AdminOnly)]
    public async Task<IActionResult> Rates([FromQuery] string? day, CancellationToken ct)
    {
        var result = await _handler.RatesAsync(day, GhostClock.UtcNow, ct);
        return result.IsSuccess ? Ok(result.Value) : BadRequest(new { error = result.Error });
    }

    /// <summary>
    /// Admin only. Moves a wrong day's answer to the day it belongs to. One shift records one day per person, so there is no
    /// second row to add; the row moves and the move is audited (owner, 4 Dec 2026).
    /// </summary>
    [HttpPost("{workerId:guid}/move")]
    [Authorize(Policy = AuthorizationPolicies.AdminOnly)]
    public async Task<IActionResult> Move(Guid workerId, [FromBody] MoveRequest? request, CancellationToken ct)
    {
        if (_currentUser.UserId is not { } userId) return Unauthorized();
        if (workerId == Guid.Empty) return RequestField.Missing("workerId");
        if (request is null || string.IsNullOrWhiteSpace(request.FromDay)) return RequestField.Missing("fromDay");
        if (string.IsNullOrWhiteSpace(request.ToDay)) return RequestField.Missing("toDay");
        var result = await _handler.MoveAsync(workerId, request.FromDay, request.ToDay, request.Reason, userId, GhostClock.UtcNow, ct);
        return result.IsSuccess ? Ok(result.Value) : BadRequest(new { error = result.Error });
    }
}
