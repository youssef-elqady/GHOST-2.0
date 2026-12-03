using GHOST.API.Security;
using GHOST.Application.Abstractions.CurrentUser;
using GHOST.Application.Cash;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GHOST.API.Controllers;

/// <summary>
/// The labels money can be taken out of the drawer under. Staff read the offered list to pick from; only the admin
/// defines, renames or stops offering a label.
/// </summary>
[ApiController]
[Authorize(Policy = AuthorizationPolicies.StaffOrAdmin)]
[Route("api/withdrawal-categories")]
public sealed class WithdrawalCategoriesController : ControllerBase
{
    private readonly WithdrawalCategoriesHandler _handler;
    private readonly ICurrentUser _currentUser;

    public WithdrawalCategoriesController(WithdrawalCategoriesHandler handler, ICurrentUser currentUser)
    {
        _handler = handler;
        _currentUser = currentUser;
    }

    public sealed record NameRequest(string? Name);

    /// <summary>Staff and admin: the labels offered right now, plus the stopped ones for the admin.</summary>
    [HttpGet]
    public async Task<IActionResult> List([FromQuery] bool includeInactive, CancellationToken cancellationToken)
        => Ok(await _handler.ListAsync(includeInactive && _currentUser.IsAdmin, cancellationToken));

    [HttpPost]
    [Authorize(Policy = AuthorizationPolicies.AdminOnly)]
    public async Task<IActionResult> Create([FromBody] NameRequest request, CancellationToken cancellationToken)
    {
        if (_currentUser.UserId is not { } actorId)
            return Unauthorized();

        var result = await _handler.CreateAsync(request.Name, actorId, cancellationToken);
        return result.IsSuccess ? StatusCode(StatusCodes.Status201Created, result.Value) : BadRequest(new { error = result.Error });
    }

    [HttpPut("{id:guid}")]
    [Authorize(Policy = AuthorizationPolicies.AdminOnly)]
    public async Task<IActionResult> Rename(Guid id, [FromBody] NameRequest request, CancellationToken cancellationToken)
    {
        var result = await _handler.RenameAsync(id, request.Name, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : BadRequest(new { error = result.Error });
    }

    [HttpPut("{id:guid}/active")]
    [Authorize(Policy = AuthorizationPolicies.AdminOnly)]
    public async Task<IActionResult> SetActive(Guid id, [FromQuery] bool active, CancellationToken cancellationToken)
    {
        var result = await _handler.SetActiveAsync(id, active, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : BadRequest(new { error = result.Error });
    }
}
