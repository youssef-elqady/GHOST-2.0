using GHOST.API.Contracts;
using GHOST.API.Security;
using GHOST.Application.Abstractions.CurrentUser;
using GHOST.Application.Catalog;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GHOST.API.Controllers;

/// <summary>The POS tiles. Staff and admin read them; only the admin adds, edits, hides, moves or deletes.</summary>
[ApiController]
[Authorize(Policy = AuthorizationPolicies.StaffOrAdmin)]
[Route("api/categories")]
public sealed class CategoriesController : ControllerBase
{
    private readonly CatalogHandler _handler;
    private readonly ICurrentUser _currentUser;

    public CategoriesController(CatalogHandler handler, ICurrentUser currentUser)
    {
        _handler = handler;
        _currentUser = currentUser;
    }

    public sealed record CreateCategoryRequest(string? Name, string? IconKey);
    public sealed record UpdateCategoryRequest(string? Name, string? IconKey, bool? IsHidden);
    public sealed record MoveProductsRequest(Guid? ToCategoryId);
    public sealed record PrepStepsRequest(string? PrepSteps);

    [HttpGet]
    public async Task<IActionResult> List(CancellationToken ct) => Ok(await _handler.ListCategoriesAsync(ct));

    [HttpPost]
    [Authorize(Policy = AuthorizationPolicies.AdminOnly)]
    public async Task<IActionResult> Create([FromBody] CreateCategoryRequest request, CancellationToken ct)
    {
        if (_currentUser.UserId is not { } userId) return Unauthorized();
        var result = await _handler.CreateCategoryAsync(request.Name, request.IconKey, userId, ct);
        return result.IsSuccess ? Ok(result.Value) : BadRequest(new { error = result.Error });
    }

    [HttpPut("{id:guid}")]
    [Authorize(Policy = AuthorizationPolicies.AdminOnly)]
    public async Task<IActionResult> Update(Guid id, [FromBody] UpdateCategoryRequest request, CancellationToken ct)
    {
        if (_currentUser.UserId is not { } userId) return Unauthorized();
        var result = await _handler.UpdateCategoryAsync(id, request.Name, request.IconKey, request.IsHidden, userId, ct);
        return result.IsSuccess ? Ok(result.Value) : BadRequest(new { error = result.Error });
    }

    /// <summary>How this family of drinks is made. The staff product card reads it; it never carries money.</summary>
    [HttpPut("{id:guid}/prep-steps")]
    [Authorize(Policy = AuthorizationPolicies.AdminOnly)]
    public async Task<IActionResult> SetPrepSteps(Guid id, [FromBody] PrepStepsRequest request, CancellationToken ct)
    {
        if (_currentUser.UserId is not { } userId) return Unauthorized();
        var result = await _handler.SetCategoryPrepStepsAsync(id, request.PrepSteps, userId, ct);
        return result.IsSuccess ? Ok(result.Value) : BadRequest(new { error = result.Error });
    }

    [HttpPost("{id:guid}/move-products")]
    [Authorize(Policy = AuthorizationPolicies.AdminOnly)]
    public async Task<IActionResult> MoveProducts(Guid id, [FromBody] MoveProductsRequest request, CancellationToken ct)
    {
        if (_currentUser.UserId is not { } userId) return Unauthorized();
        if (request.ToCategoryId is not { } toCategoryId) return RequestField.Missing("toCategoryId");
        var result = await _handler.MoveProductsAsync(id, toCategoryId, userId, ct);
        return result.IsSuccess ? Ok(new { moved = result.Value }) : BadRequest(new { error = result.Error });
    }

    [HttpDelete("{id:guid}")]
    [Authorize(Policy = AuthorizationPolicies.AdminOnly)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        if (_currentUser.UserId is not { } userId) return Unauthorized();
        var result = await _handler.DeleteCategoryAsync(id, userId, ct);
        return result.IsSuccess ? NoContent() : BadRequest(new { error = result.Error });
    }
}
