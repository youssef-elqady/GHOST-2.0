using GHOST.API.Security;
using GHOST.Application.Reads;
using GHOST.Domain.Enums;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GHOST.API.Controllers;

internal static class ReadResponse
{
    public static IActionResult From<T>(ControllerBase c, ReadResult<T> r) => r.Outcome switch
    {
        ReadOutcome.Ok => c.Ok(r.Value),
        ReadOutcome.NotFound => c.NotFound(new { error = "Not found." }),
        ReadOutcome.Invalid => c.BadRequest(new { error = r.Error }),
        _ => c.Forbid()
    };
}

[ApiController]
[Authorize(Policy = AuthorizationPolicies.StaffOrAdmin)]
[Route("api/business-days")]
public sealed class BusinessDayReadsController : ControllerBase
{
    private readonly OperationsReadHandler _reads;
    public BusinessDayReadsController(OperationsReadHandler reads) => _reads = reads;

    /// <summary>The open business day (needed to open a shift), or 404 when none is open.</summary>
    [HttpGet("current")]
    public async Task<IActionResult> Current(CancellationToken ct) =>
        ReadResponse.From(this, await _reads.GetCurrentBusinessDayAsync(ct));

    /// <summary>
    /// The venue's calendar date on the one Cairo clock, so no client computes the business date from its
    /// own machine clock or its display time-zone preference.
    /// </summary>
    [HttpGet("venue-today")]
    public IActionResult VenueToday()
        => Ok(new { date = GHOST.Application.Common.VenueClock.Today(GHOST.Domain.Common.GhostClock.UtcNow).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) });
}

[ApiController]
[Authorize(Policy = AuthorizationPolicies.StaffOrAdmin)]
[Route("api/shifts")]
public sealed class ShiftsController : ControllerBase
{
    private readonly OperationsReadHandler _reads;
    private readonly GHOST.Application.Abstractions.CurrentUser.ICurrentUser _currentUser;
    private readonly GHOST.Application.Abstractions.Persistence.IShiftRepository _shifts;
    private readonly GHOST.Application.Cash.TreasuryHandler _treasury;
    private readonly GHOST.API.Security.ShiftAccess _shiftAccess;
    public ShiftsController(
        OperationsReadHandler reads,
        GHOST.Application.Abstractions.CurrentUser.ICurrentUser currentUser,
        GHOST.Application.Abstractions.Persistence.IShiftRepository shifts,
        GHOST.Application.Cash.TreasuryHandler treasury,
        GHOST.API.Security.ShiftAccess shiftAccess)
    {
        _reads = reads;
        _currentUser = currentUser;
        _shifts = shifts;
        _treasury = treasury;
        _shiftAccess = shiftAccess;
    }

    /// <summary>
    /// What the drawer holds right now, so the person opening the next shift opens with the real number: the last
    /// closing minus anything the owner collected from it since (owner, 19:13). Zero when no shift has ever closed,
    /// null while a shift is still open. The owner asked for this number to be shown (3 Dec 2026).
    /// </summary>
    [HttpGet("expected-opening")]
    public async Task<IActionResult> ExpectedOpening(CancellationToken ct) =>
        Ok(new { amount = await _treasury.GetExpectedOpeningAsync(ct) });

    /// <summary>Staff never see drawer money (opening balance, expected, counted, difference). Admin sees everything.</summary>
    /// <summary>
    /// Staff close blind: the expected cash, the counted cash and the difference never leave the server for a staff token.
    /// The opening amount stays because it is the one figure the rule allows (the shift's own opening, carried from the
    /// last close). Admin gets everything.
    /// </summary>
    private ReadResult<ShiftDto> ForCaller(ReadResult<ShiftDto> r) =>
        _currentUser.IsAdmin || r.Outcome != ReadOutcome.Ok || r.Value is null
            ? r
            : ReadResult<ShiftDto>.Ok(r.Value with
            {
                // Not zero: a zero is a figure the screen could print, and the rule is that the cashier never sees one.
                OpeningCash = null,
                ExpectedCash = null,
                ActualCash = null,
                CashDifference = null,
            });

    /// <summary>The caller's own open shift, or 404 when none.</summary>
    [HttpGet("current")]
    public async Task<IActionResult> Current(CancellationToken ct) =>
        ReadResponse.From(this, ForCaller(await _reads.GetCurrentShiftAsync(ct)));

    /// <summary>
    /// One shift by id. Admin: any shift. Staff: only their own - the route carried StaffOrAdmin with no ownership test,
    /// so a staff token could read any shift by its id (15 Dec 2026).
    /// </summary>
    [HttpGet("{id:guid}")]
    public async Task<IActionResult> Get(Guid id, CancellationToken ct)
    {
        if (!await _shiftAccess.CanReadShiftAsync(id, ct))
            return Forbid();
        return ReadResponse.From(this, ForCaller(await _reads.GetShiftAsync(id, ct)));
    }

    [HttpGet]
    [Authorize(Policy = AuthorizationPolicies.AdminOnly)]
    public async Task<IActionResult> List(
        [FromQuery] DateTimeOffset? from, [FromQuery] DateTimeOffset? to, [FromQuery] Guid? staffUserId,
        [FromQuery] ShiftStatus? status, [FromQuery] int? page, [FromQuery] int? pageSize, CancellationToken ct) =>
        ReadResponse.From(this, await _reads.ListShiftsAsync(new ShiftFilter(from, to, staffUserId, status), page, pageSize, ct));
}

[ApiController]
[Authorize(Policy = AuthorizationPolicies.AdminOnly)]
[Route("api/audit-logs")]
public sealed class AuditLogsController : ControllerBase
{
    private readonly OperationsReadHandler _reads;
    public AuditLogsController(OperationsReadHandler reads) => _reads = reads;

    [HttpGet]
    public async Task<IActionResult> List(
        [FromQuery] DateTimeOffset? from, [FromQuery] DateTimeOffset? to, [FromQuery] Guid? userId,
        [FromQuery] string? entityType, [FromQuery] string? entityId, [FromQuery] string? action,
        [FromQuery] int? page, [FromQuery] int? pageSize, CancellationToken ct) =>
        ReadResponse.From(this, await _reads.ListAuditLogsAsync(
            new AuditLogFilter(from, to, userId, entityType, entityId, action), page, pageSize, ct));
}

[ApiController]
[Authorize(Policy = AuthorizationPolicies.AdminOnly)]
[Route("api/users")]
public sealed class UsersController : ControllerBase
{
    private readonly OperationsReadHandler _reads;
    public UsersController(OperationsReadHandler reads) => _reads = reads;

    [HttpGet]
    public async Task<IActionResult> List(
        [FromQuery] string? role, [FromQuery] bool? isActive, [FromQuery] int? page, [FromQuery] int? pageSize,
        CancellationToken ct) =>
        ReadResponse.From(this, await _reads.ListUsersAsync(role, isActive, page, pageSize, ct));
}

[ApiController]
[Authorize(Policy = AuthorizationPolicies.StaffOrAdmin)]
[Route("api/sessions")]
public sealed class SessionReadsController : ControllerBase
{
    private readonly OperationsReadHandler _reads;
    private readonly GHOST.Application.Sessions.SessionPolicy _policy;
    public SessionReadsController(OperationsReadHandler reads, GHOST.Application.Sessions.SessionPolicy policy)
    {
        _reads = reads;
        _policy = policy;
    }

    /// <summary>Admin: all sessions. Staff: active sessions plus sessions started or ended in their own shifts.</summary>
    [HttpGet]
    public async Task<IActionResult> List(
        [FromQuery] Guid? shiftId, [FromQuery] SessionStatus? status, [FromQuery] Guid? deviceId,
        [FromQuery] DateTimeOffset? from, [FromQuery] DateTimeOffset? to,
        [FromQuery] int? page, [FromQuery] int? pageSize, CancellationToken ct, [FromQuery] bool? needsReview = null) =>
        ReadResponse.From(this, await _reads.ListSessionsAsync(
            new SessionFilter(shiftId, status, deviceId, from, to, needsReview), page, pageSize, ct));

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> Get(Guid id, CancellationToken ct)
    {
        var result = await _reads.GetSessionAsync(id, ct);
        // The staff screen needs the window to know when cancelling stops being free. It is a rule, not a secret.
        return ReadResponse.From(this, result.Value is null
            ? result
            : result with { Value = result.Value with { CancelWindowSeconds = _policy.CancelWindowSeconds } });
    }
}
