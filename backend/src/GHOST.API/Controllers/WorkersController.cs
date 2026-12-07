using GHOST.API.Contracts;
using GHOST.API.Security;
using GHOST.Application.Abstractions.CurrentUser;
using GHOST.Application.Workers;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using GHOST.Domain.Common;

namespace GHOST.API.Controllers;

/// <summary>
/// Workers who take cash from the drawer. Staff list workers, add one once, record a withdrawal and see their own entries of the open shift.
/// Wages, days and balances are admin only.
/// </summary>
[ApiController]
public sealed class WorkersController : ControllerBase
{
    private readonly WorkersHandler _handler;
    private readonly AttendanceHandler _attendance;
    private readonly ICurrentUser _currentUser;

    public WorkersController(WorkersHandler handler, AttendanceHandler attendance, ICurrentUser currentUser)
    {
        _handler = handler;
        _attendance = attendance;
        _currentUser = currentUser;
    }

    public sealed record CreateWorkerRequest(string? Name, Guid? LinkedUserId = null);
    public sealed record WithdrawalRequest(Guid? WorkerId, decimal? Amount, string? Note, string? IdempotencyKey);
    public sealed record WageRequest(decimal? MonthlySalary, string? EffectiveFrom);
    public sealed record ReverseRequest(string? Reason);
    public sealed record DaysRequest(string? Month, decimal? DaysWorked);
    public sealed record DayRateRequest(decimal? DailyRate, string? EffectiveFrom);
    public sealed record DayRateEndRequest(string? EndsOn);

    [HttpGet("api/workers")]
    [Authorize(Policy = AuthorizationPolicies.StaffOrAdmin)]
    public async Task<IActionResult> List(CancellationToken ct) => Ok(await _handler.ListAsync(ct));

    /// <summary>Only the admin adds a person (a cashier account or a helper). Staff pick from this list and cannot add names.</summary>
    [HttpPost("api/workers")]
    [Authorize(Policy = AuthorizationPolicies.AdminOnly)]
    public async Task<IActionResult> Create([FromBody] CreateWorkerRequest? request, CancellationToken ct)
    {
        if (_currentUser.UserId is not { } userId) return Unauthorized();
        if (request is null || string.IsNullOrWhiteSpace(request.Name)) return RequestField.Missing("name");
        var result = await _handler.CreateAsync(request.Name, request.LinkedUserId, userId, ct);
        return result.IsSuccess ? Ok(result.Value) : BadRequest(new { error = result.Error });
    }

    public sealed record RenameWorkerRequest(string? Name);

    /// <summary>Admin only. Fix a name. The history (wages, days, withdrawals) stays attached.</summary>
    [HttpPut("api/workers/{workerId:guid}/name")]
    [Authorize(Policy = AuthorizationPolicies.AdminOnly)]
    public async Task<IActionResult> Rename(Guid workerId, [FromBody] RenameWorkerRequest? request, CancellationToken ct)
    {
        if (_currentUser.UserId is not { } userId) return Unauthorized();
        if (workerId == Guid.Empty) return RequestField.Missing("workerId");
        if (request is null || string.IsNullOrWhiteSpace(request.Name)) return RequestField.Missing("name");
        var result = await _handler.RenameAsync(workerId, request.Name, userId, ct);
        return result.IsSuccess ? Ok(result.Value) : BadRequest(new { error = result.Error });
    }

    /// <summary>Admin only. Hides a person (a test entry, someone who left). Their history stays.</summary>
    [HttpPost("api/workers/{workerId:guid}/deactivate")]
    [Authorize(Policy = AuthorizationPolicies.AdminOnly)]
    public async Task<IActionResult> Deactivate(Guid workerId, CancellationToken ct)
    {
        if (_currentUser.UserId is not { } adminId) return Unauthorized();
        if (workerId == Guid.Empty) return RequestField.Missing("workerId");
        var result = await _handler.DeactivateAsync(workerId, adminId, ct);
        return result.IsSuccess ? Ok(new { ok = true }) : BadRequest(new { error = result.Error });
    }

    [HttpPost("api/worker-withdrawals")]
    [Authorize(Policy = AuthorizationPolicies.StaffOrAdmin)]
    public async Task<IActionResult> Withdraw([FromBody] WithdrawalRequest? request, CancellationToken ct)
    {
        if (_currentUser.UserId is not { } userId) return Unauthorized();
        if (request is null) return RequestField.Missing("workerId");
        if (request.WorkerId is not { } workerId || workerId == Guid.Empty) return RequestField.Missing("workerId");
        // Money: a withdrawal of nothing is not a withdrawal, so a missing amount is refused rather than recorded as zero.
        if (request.Amount is not { } amount) return RequestField.Missing("amount");
        var result = await _handler.RecordWithdrawalAsync(new RecordWorkerWithdrawalCommand(workerId, amount, userId, request.Note, request.IdempotencyKey), ct);
        return result.IsSuccess ? StatusCode(StatusCodes.Status201Created, result.Value) : BadRequest(new { error = result.Error });
    }

    [HttpPost("api/worker-withdrawals/{withdrawalId:guid}/reverse")]
    [Authorize(Policy = AuthorizationPolicies.AdminOnly)]
    public async Task<IActionResult> Reverse(Guid withdrawalId, [FromBody] ReverseRequest? request, CancellationToken ct)
    {
        if (_currentUser.UserId is not { } adminId) return Unauthorized();
        if (withdrawalId == Guid.Empty) return RequestField.Missing("withdrawalId");
        if (request is null || string.IsNullOrWhiteSpace(request.Reason)) return RequestField.Missing("reason");
        var result = await _handler.ReverseWithdrawalAsync(withdrawalId, request.Reason, adminId, ct);
        return result.IsSuccess ? Ok(new { ok = true }) : BadRequest(new { error = result.Error });
    }

    [HttpGet("api/worker-withdrawals/mine")]
    [Authorize(Policy = AuthorizationPolicies.StaffOrAdmin)]
    public async Task<IActionResult> Mine(CancellationToken ct)
    {
        if (_currentUser.UserId is not { } userId) return Unauthorized();
        return Ok(await _handler.ListMineAsync(userId, ct));
    }

    [HttpGet("api/workers/balances")]
    [Authorize(Policy = AuthorizationPolicies.AdminOnly)]
    public async Task<IActionResult> Balances([FromQuery] string? month, CancellationToken ct)
    {
        var result = await _handler.BalancesAsync(month, GhostClock.UtcNow, ct);
        return result.IsSuccess ? Ok(result.Value) : BadRequest(new { error = result.Error });
    }

    [HttpGet("api/workers/{workerId:guid}/withdrawals")]
    [Authorize(Policy = AuthorizationPolicies.AdminOnly)]
    public async Task<IActionResult> Entries(Guid workerId, [FromQuery] string? month, CancellationToken ct)
    {
        var result = await _handler.ListForWorkerAsync(workerId, month, GhostClock.UtcNow, ct);
        return result.IsSuccess ? Ok(result.Value) : BadRequest(new { error = result.Error });
    }

    [HttpPut("api/workers/{workerId:guid}/wage")]
    [Authorize(Policy = AuthorizationPolicies.AdminOnly)]
    public async Task<IActionResult> SetWage(Guid workerId, [FromBody] WageRequest? request, CancellationToken ct)
    {
        if (_currentUser.UserId is not { } adminId) return Unauthorized();
        if (workerId == Guid.Empty) return RequestField.Missing("workerId");
        if (request?.MonthlySalary is not { } salary) return RequestField.Missing("monthlySalary");
        if (string.IsNullOrWhiteSpace(request.EffectiveFrom)) return RequestField.Missing("effectiveFrom");
        var result = await _handler.SetWageAsync(workerId, salary, request.EffectiveFrom, adminId, ct);
        return result.IsSuccess ? Ok(new { ok = true }) : BadRequest(new { error = result.Error });
    }

    /// <summary>Admin only. A fixed rate for one working day, starting on a date: earlier days keep the rate they earned.</summary>
    [HttpPut("api/workers/{workerId:guid}/day-rate")]
    [Authorize(Policy = AuthorizationPolicies.AdminOnly)]
    public async Task<IActionResult> SetDayRate(Guid workerId, [FromBody] DayRateRequest? request, CancellationToken ct)
    {
        if (_currentUser.UserId is not { } adminId) return Unauthorized();
        if (workerId == Guid.Empty) return RequestField.Missing("workerId");
        if (request?.DailyRate is not { } rate) return RequestField.Missing("dailyRate");
        if (string.IsNullOrWhiteSpace(request.EffectiveFrom)) return RequestField.Missing("effectiveFrom");
        var result = await _attendance.SetDayRateAsync(workerId, rate, request.EffectiveFrom, adminId, GhostClock.UtcNow, ct);
        return result.IsSuccess ? Ok(new { ok = true }) : BadRequest(new { error = result.Error });
    }

    /// <summary>Admin only. Ends a day rate on a date: that day is still paid, the days after it are not.</summary>
    [HttpPut("api/workers/{workerId:guid}/day-rate/end")]
    [Authorize(Policy = AuthorizationPolicies.AdminOnly)]
    public async Task<IActionResult> EndDayRate(Guid workerId, [FromBody] DayRateEndRequest? request, CancellationToken ct)
    {
        if (_currentUser.UserId is not { } adminId) return Unauthorized();
        if (workerId == Guid.Empty) return RequestField.Missing("workerId");
        if (request is null || string.IsNullOrWhiteSpace(request.EndsOn)) return RequestField.Missing("endsOn");
        var result = await _attendance.EndDayRateAsync(workerId, request.EndsOn, adminId, GhostClock.UtcNow, ct);
        return result.IsSuccess ? Ok(new { ok = true }) : BadRequest(new { error = result.Error });
    }

    [HttpPut("api/workers/{workerId:guid}/days")]
    [Authorize(Policy = AuthorizationPolicies.AdminOnly)]
    public async Task<IActionResult> SetDays(Guid workerId, [FromBody] DaysRequest? request, CancellationToken ct)
    {
        if (_currentUser.UserId is not { } adminId) return Unauthorized();
        if (workerId == Guid.Empty) return RequestField.Missing("workerId");
        if (request is null || string.IsNullOrWhiteSpace(request.Month)) return RequestField.Missing("month");
        if (request.DaysWorked is not { } days) return RequestField.Missing("daysWorked");
        var result = await _handler.SetDaysAsync(workerId, request.Month, days, adminId, ct);
        return result.IsSuccess ? Ok(new { ok = true }) : BadRequest(new { error = result.Error });
    }
}
