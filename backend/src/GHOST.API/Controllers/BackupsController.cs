using GHOST.API.Security;
using GHOST.Application.Abstractions.CurrentUser;
using GHOST.Application.Backup;
using GHOST.Domain.Entities;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GHOST.API.Controllers;

[ApiController]
[Authorize(Policy = AuthorizationPolicies.AdminOnly)]
[Route("api/backups")]
public sealed class BackupsController : ControllerBase
{
    private readonly BackupHandler _handler;
    private readonly RestoreRehearsalHandler _rehearsal;
    private readonly ICurrentUser _currentUser;

    public BackupsController(BackupHandler handler, RestoreRehearsalHandler rehearsal, ICurrentUser currentUser)
    {
        _handler = handler;
        _rehearsal = rehearsal;
        _currentUser = currentUser;
    }

    [HttpGet]
    public async Task<IActionResult> List([FromQuery] int take = 30, CancellationToken cancellationToken = default)
        => Ok(await _handler.ListAsync(take, cancellationToken));

    /// <summary>Runs a backup now and waits for it, including the restore verification.</summary>
    [HttpPost]
    public async Task<IActionResult> Run(CancellationToken cancellationToken)
    {
        if (_currentUser.UserId is not { } actorId)
            return Unauthorized();

        var result = await _handler.RunAsync(BackupType.Manual, actorId, cancellationToken);
        return result.IsSuccess
            ? StatusCode(StatusCodes.Status201Created, result.Value)
            : BadRequest(new { error = result.Error });
    }

    /// <summary>
    /// Restores a verified backup into a temporary scratch database, proves the copy opens and carries the schema, then
    /// drops it. The venue database is only read. Without a backup id the newest verified backup is used.
    /// </summary>
    [HttpPost("rehearsal")]
    public async Task<IActionResult> Rehearse([FromQuery] Guid? backupId, CancellationToken cancellationToken)
    {
        if (_currentUser.UserId is not { } actorId)
            return Unauthorized();

        var result = await _rehearsal.RunAsync(backupId, actorId, cancellationToken);
        return result.IsSuccess
            ? Ok(result.Value)
            : BadRequest(new { error = result.Error });
    }
}
