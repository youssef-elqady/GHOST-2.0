using System.Text.Json;
using GHOST.API.Security;
using GHOST.Application.Abstractions.Auditing;
using GHOST.Application.Abstractions.CurrentUser;
using GHOST.Domain.Entities;
using GHOST.Domain.Exceptions;
using GHOST.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace GHOST.API.Controllers;

/// <summary>
/// Jobs the Admin gives to staff. Admin creates, sees and cancels every task. A staff member sees only the open tasks given to
/// them and can only mark those done. Tasks carry no money and no alerts.
/// </summary>
[ApiController]
[Authorize(Policy = AuthorizationPolicies.StaffOrAdmin)]
[Route("api/staff-tasks")]
public sealed class StaffTasksController : ControllerBase
{
    private readonly GHOSTDbContext _db;
    private readonly ICurrentUser _currentUser;
    private readonly IAuditTrail _audit;

    public StaffTasksController(GHOSTDbContext db, ICurrentUser currentUser, IAuditTrail audit)
    {
        _db = db;
        _currentUser = currentUser;
        _audit = audit;
    }

    public sealed record CreateTaskRequest(Guid StaffUserId, string? Title, string? Details, DateOnly? DueDate);

    public sealed record DoneTaskRequest(string? Note);

    public sealed record TaskDto(Guid Id, Guid AssignedToId, string AssignedToName, string Title, string? Details, DateOnly? DueDate, string Status, DateTimeOffset CreatedAt, DateTimeOffset? ClosedAt, string? DoneNote);

    [HttpPost]
    [Authorize(Policy = AuthorizationPolicies.AdminOnly)]
    public async Task<IActionResult> Create([FromBody] CreateTaskRequest request, CancellationToken cancellationToken)
    {
        if (_currentUser.UserId is not { } adminId)
            return Unauthorized();
        if (!await _db.Users.AsNoTracking().AnyAsync(u => u.Id == request.StaffUserId && u.IsActive, cancellationToken))
            return BadRequest(new { error = "Staff member not found." });

        StaffTask task;
        try
        {
            task = StaffTask.Create(request.StaffUserId, adminId, request.Title ?? string.Empty, request.Details, request.DueDate);
        }
        catch (BusinessRuleValidationException ex)
        {
            return BadRequest(new { error = ex.Message });
        }

        _db.StaffTasks.Add(task);
        _audit.Record(adminId, "StaffTask.Created", nameof(StaffTask), task.Id.ToString("D"),
            JsonSerializer.Serialize(new { task.AssignedToId, task.Title, task.DueDate }));
        await _db.SaveChangesAsync(cancellationToken);
        return StatusCode(StatusCodes.Status201Created, new { id = task.Id });
    }

    /// <summary>Admin: every task, newest first, optionally one status. Staff: only their own open tasks.</summary>
    [HttpGet]
    public async Task<IActionResult> List([FromQuery] string? status, CancellationToken cancellationToken)
    {
        if (_currentUser.UserId is not { } actorId)
            return Unauthorized();

        var query = _db.StaffTasks.AsNoTracking().AsQueryable();
        if (_currentUser.IsAdmin)
        {
            if (!string.IsNullOrWhiteSpace(status))
            {
                if (!Enum.TryParse<StaffTaskStatus>(status, true, out var wanted))
                    return BadRequest(new { error = "Unknown status." });
                query = query.Where(t => t.Status == wanted);
            }
        }
        else
        {
            query = query.Where(t => t.AssignedToId == actorId && t.Status == StaffTaskStatus.Open);
        }

        var rows = await (from t in query
                          join u in _db.Users.AsNoTracking() on t.AssignedToId equals u.Id
                          orderby t.CreatedAt descending
                          select new { t, u.FullName }).Take(200).ToListAsync(cancellationToken);

        return Ok(rows.Select(r => new TaskDto(r.t.Id, r.t.AssignedToId, r.FullName, r.t.Title, r.t.Details, r.t.DueDate, r.t.Status.ToString(),
            r.t.CreatedAt, r.t.ClosedAt, r.t.DoneNote)));
    }

    /// <summary>Only the staff member the task was given to can mark it done.</summary>
    [HttpPost("{id:guid}/done")]
    public async Task<IActionResult> Done(Guid id, [FromBody] DoneTaskRequest request, CancellationToken cancellationToken)
    {
        if (_currentUser.UserId is not { } actorId)
            return Unauthorized();

        var task = await _db.StaffTasks.FirstOrDefaultAsync(t => t.Id == id, cancellationToken);
        if (task is null || task.AssignedToId != actorId)
            return NotFound(new { error = "Task not found." });

        try
        {
            task.MarkDone(request?.Note);
        }
        catch (BusinessRuleValidationException ex)
        {
            return BadRequest(new { error = ex.Message });
        }

        _audit.Record(actorId, "StaffTask.Done", nameof(StaffTask), task.Id.ToString("D"),
            JsonSerializer.Serialize(new { task.Title, task.DoneNote }));
        await _db.SaveChangesAsync(cancellationToken);
        return NoContent();
    }

    [HttpPost("{id:guid}/cancel")]
    [Authorize(Policy = AuthorizationPolicies.AdminOnly)]
    public async Task<IActionResult> Cancel(Guid id, CancellationToken cancellationToken)
    {
        if (_currentUser.UserId is not { } adminId)
            return Unauthorized();

        var task = await _db.StaffTasks.FirstOrDefaultAsync(t => t.Id == id, cancellationToken);
        if (task is null)
            return NotFound(new { error = "Task not found." });

        try
        {
            task.Cancel();
        }
        catch (BusinessRuleValidationException ex)
        {
            return BadRequest(new { error = ex.Message });
        }

        _audit.Record(adminId, "StaffTask.Cancelled", nameof(StaffTask), task.Id.ToString("D"),
            JsonSerializer.Serialize(new { task.Title }));
        await _db.SaveChangesAsync(cancellationToken);
        return NoContent();
    }
}
