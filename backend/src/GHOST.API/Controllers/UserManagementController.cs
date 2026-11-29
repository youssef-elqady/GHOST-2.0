using GHOST.Domain.Common;
using System.Text.Json;
using GHOST.API.Authentication;
using GHOST.API.Security;
using GHOST.Application.Abstractions.CurrentUser;
using GHOST.Domain.Entities;
using GHOST.Infrastructure.Identity;
using GHOST.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;

namespace GHOST.API.Controllers;

/// <summary>
/// Admin-only management of Staff accounts. Identity only: no financial or session logic.
/// Passwords are typed by the Admin, must satisfy the normal password policy, and force a change at first login.
/// Passwords are never written to the audit log.
/// </summary>
[ApiController]
[Authorize(Policy = AuthorizationPolicies.AdminOnly)]
[Route("api/users")]
public sealed class UserManagementController : ControllerBase
{
    private readonly UserManager<ApplicationUser> _users;
    private readonly RefreshTokenService _refreshTokens;
    private readonly ICurrentUser _currentUser;
    private readonly GHOSTDbContext _db;

    public UserManagementController(
        UserManager<ApplicationUser> users,
        RefreshTokenService refreshTokens,
        ICurrentUser currentUser,
        GHOSTDbContext db)
    {
        _users = users;
        _refreshTokens = refreshTokens;
        _currentUser = currentUser;
        _db = db;
    }

    public sealed record CreateStaffRequest(string? UserName, string? FullName, string? InitialPassword);
    public sealed record ResetPasswordRequest(string? NewPassword);

    [HttpPost("staff")]
    public async Task<IActionResult> CreateStaff([FromBody] CreateStaffRequest request, CancellationToken ct)
    {
        if (_currentUser.UserId is not { } adminId)
            return Unauthorized();
        var userName = request?.UserName?.Trim();
        var fullName = request?.FullName?.Trim();
        if (string.IsNullOrWhiteSpace(userName) || userName.Length > 64 || string.IsNullOrWhiteSpace(fullName) ||
            fullName.Length > 128 || string.IsNullOrEmpty(request?.InitialPassword) || request.InitialPassword.Length > 128)
            return BadRequest(new { error = "invalid_request" });
        if (await _users.FindByNameAsync(userName) is not null)
            return Conflict(new { error = "username_taken" });

        var user = new ApplicationUser
        {
            UserName = userName,
            FullName = fullName,
            IsActive = true,
            MustChangePassword = true,
            CreatedByAdminId = adminId,
        };
        var created = await _users.CreateAsync(user, request.InitialPassword);
        if (!created.Succeeded)
            return BadRequest(new { error = "password_or_user_rejected", codes = created.Errors.Select(e => e.Code).ToArray() });
        var role = await _users.AddToRoleAsync(user, "Staff");
        if (!role.Succeeded)
        {
            await _users.DeleteAsync(user);
            return BadRequest(new { error = "role_rejected", codes = role.Errors.Select(e => e.Code).ToArray() });
        }

        await AuditAsync(adminId, "User.StaffCreated", user.Id, new { user.UserName, user.FullName, Role = "Staff", user.MustChangePassword }, ct);
        return StatusCode(StatusCodes.Status201Created, new { id = user.Id });
    }

    [HttpPost("{id:guid}/reset-password")]
    public async Task<IActionResult> ResetPassword(Guid id, [FromBody] ResetPasswordRequest request, CancellationToken ct)
    {
        if (_currentUser.UserId is not { } adminId)
            return Unauthorized();
        if (string.IsNullOrEmpty(request?.NewPassword) || request.NewPassword.Length > 128)
            return BadRequest(new { error = "invalid_request" });
        var user = await FindStaffAsync(id);
        if (user is null)
            return NotFound(new { error = "staff_user_not_found" });

        // Validate with the configured policy BEFORE removing the old password, so a rejected password never leaves the account without one.
        var failures = new List<string>();
        foreach (var validator in _users.PasswordValidators)
        {
            var validation = await validator.ValidateAsync(_users, user, request.NewPassword);
            if (!validation.Succeeded)
                failures.AddRange(validation.Errors.Select(e => e.Code));
        }
        if (failures.Count > 0)
            return BadRequest(new { error = "password_rejected", codes = failures.Distinct().ToArray() });

        if (await _users.HasPasswordAsync(user))
        {
            var removed = await _users.RemovePasswordAsync(user);
            if (!removed.Succeeded)
                return StatusCode(StatusCodes.Status500InternalServerError, new { error = "reset_failed" });
        }
        var added = await _users.AddPasswordAsync(user, request.NewPassword);
        if (!added.Succeeded)
            return BadRequest(new { error = "password_rejected", codes = added.Errors.Select(e => e.Code).ToArray() });

        user.MustChangePassword = true;
        user.UpdatedAt = GhostClock.UtcNow;
        await _users.UpdateAsync(user);
        await _users.UpdateSecurityStampAsync(user);
        await _users.ResetAccessFailedCountAsync(user);
        await _users.SetLockoutEndDateAsync(user, null);
        await _refreshTokens.RevokeAllForUserAsync(user.Id, RefreshTokenService.SessionsRevokedReason, ct);
        await AuditAsync(adminId, "User.PasswordReset", user.Id, new { user.UserName, MustChangePassword = true }, ct);
        return NoContent();
    }

    [HttpPost("{id:guid}/deactivate")]
    public Task<IActionResult> Deactivate(Guid id, CancellationToken ct) => SetActiveAsync(id, false, ct);

    [HttpPost("{id:guid}/activate")]
    public Task<IActionResult> Activate(Guid id, CancellationToken ct) => SetActiveAsync(id, true, ct);

    private async Task<IActionResult> SetActiveAsync(Guid id, bool active, CancellationToken ct)
    {
        if (_currentUser.UserId is not { } adminId)
            return Unauthorized();
        var user = await FindStaffAsync(id);
        if (user is null)
            return NotFound(new { error = "staff_user_not_found" });
        if (user.IsActive == active)
            return NoContent();

        user.IsActive = active;
        user.UpdatedAt = GhostClock.UtcNow;
        await _users.UpdateAsync(user);
        if (!active)
        {
            await _users.UpdateSecurityStampAsync(user);
            await _refreshTokens.RevokeAllForUserAsync(user.Id, RefreshTokenService.SessionsRevokedReason, ct);
        }
        await AuditAsync(adminId, active ? "User.Activated" : "User.Deactivated", user.Id, new { user.UserName, user.IsActive }, ct);
        return NoContent();
    }

    /// <summary>Only Staff accounts can be managed here. Admin accounts are never changed through this API.</summary>
    private async Task<ApplicationUser?> FindStaffAsync(Guid id)
    {
        var user = await _users.FindByIdAsync(id.ToString("D"));
        return user is not null && await _users.IsInRoleAsync(user, "Staff") && !await _users.IsInRoleAsync(user, "Admin") ? user : null;
    }

    private async Task AuditAsync(Guid adminId, string action, Guid targetId, object payload, CancellationToken ct)
    {
        _db.AuditLogs.Add(AuditLog.Create("User", adminId, action, "User", targetId.ToString("D"), null, JsonSerializer.Serialize(payload)));
        await _db.SaveChangesAsync(ct);
    }
}
