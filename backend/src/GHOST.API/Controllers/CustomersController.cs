using GHOST.API.Security;
using GHOST.Application.Abstractions.CurrentUser;
using GHOST.Application.Customers;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GHOST.API.Controllers;

/// <summary>The people list used by the debt and special-price pickers. Staff and admin can read it and add a person once.</summary>
[ApiController]
[Authorize(Policy = AuthorizationPolicies.StaffOrAdmin)]
[Route("api/customers")]
public sealed class CustomersController : ControllerBase
{
    private readonly CustomersHandler _handler;
    private readonly ICurrentUser _currentUser;

    public CustomersController(CustomersHandler handler, ICurrentUser currentUser)
    {
        _handler = handler;
        _currentUser = currentUser;
    }

    public sealed record CreateCustomerRequest(string? Name, string? Phone);
    public sealed record UpdateCustomerRequest(string? Name, string? Phone);

    [HttpGet]
    public async Task<IActionResult> List([FromQuery] string? search, [FromQuery] bool includeInactive, CancellationToken ct)
        => Ok(await _handler.ListAsync(search, includeInactive, ct));

    /// <summary>Edit the name or phone. Admin only. The history stays attached.</summary>
    [HttpPut("{id:guid}")]
    [Authorize(Policy = AuthorizationPolicies.AdminOnly)]
    public async Task<IActionResult> Update(Guid id, [FromBody] UpdateCustomerRequest request, CancellationToken ct)
    {
        if (_currentUser.UserId is not { } userId)
            return Unauthorized();
        var result = await _handler.UpdateAsync(id, request.Name, request.Phone, userId, ct);
        return result.IsSuccess ? Ok(result.Value) : BadRequest(new { error = result.Error });
    }

    /// <summary>Hide the person from pickers. Nothing is deleted.</summary>
    [HttpPost("{id:guid}/deactivate")]
    [Authorize(Policy = AuthorizationPolicies.AdminOnly)]
    public async Task<IActionResult> Deactivate(Guid id, CancellationToken ct)
    {
        if (_currentUser.UserId is not { } userId)
            return Unauthorized();
        var result = await _handler.SetActiveAsync(id, false, userId, ct);
        return result.IsSuccess ? Ok(result.Value) : BadRequest(new { error = result.Error });
    }

    [HttpPost("{id:guid}/reactivate")]
    [Authorize(Policy = AuthorizationPolicies.AdminOnly)]
    public async Task<IActionResult> Reactivate(Guid id, CancellationToken ct)
    {
        if (_currentUser.UserId is not { } userId)
            return Unauthorized();
        var result = await _handler.SetActiveAsync(id, true, userId, ct);
        return result.IsSuccess ? Ok(result.Value) : BadRequest(new { error = result.Error });
    }

    [HttpPost]
    public async Task<IActionResult> Create([FromBody] CreateCustomerRequest request, CancellationToken ct)
    {
        if (_currentUser.UserId is not { } userId)
            return Unauthorized();
        var result = await _handler.CreateAsync(request.Name, request.Phone, userId, ct);
        return result.IsSuccess ? Ok(result.Value) : BadRequest(new { error = result.Error });
    }
}
