using GHOST.API.Security;
using GHOST.Application.Abstractions.CurrentUser;
using GHOST.Application.Catalog;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GHOST.API.Controllers;

/// <summary>Ingredients and drink recipes. Admin only: recipes carry cost.</summary>
[ApiController]
[Authorize(Policy = AuthorizationPolicies.AdminOnly)]
[Route("api")]
public sealed class RecipesController : ControllerBase
{
    private readonly CatalogHandler _handler;
    private readonly ICurrentUser _currentUser;

    public RecipesController(CatalogHandler handler, ICurrentUser currentUser)
    {
        _handler = handler;
        _currentUser = currentUser;
    }

    public sealed record CreateIngredientRequest(string? Name, string? Unit);
    public sealed record RecipeLineRequest(decimal Quantity);

    [HttpPost("ingredients")]
    public async Task<IActionResult> CreateIngredient([FromBody] CreateIngredientRequest request, CancellationToken ct)
    {
        if (_currentUser.UserId is not { } userId) return Unauthorized();
        var result = await _handler.CreateIngredientAsync(request.Name, request.Unit, userId, ct);
        return result.IsSuccess ? Ok(result.Value) : BadRequest(new { error = result.Error });
    }

    /// <summary>Cost of every drink with a recipe, lines included. Admin only (the whole controller is).</summary>
    [HttpGet("recipes/costs")]
    public async Task<IActionResult> ListCosts(CancellationToken ct) => Ok(await _handler.ListDrinkCostsAsync(ct));

    [HttpGet("products/{productId:guid}/recipe")]
    public async Task<IActionResult> Get(Guid productId, CancellationToken ct)
    {
        var result = await _handler.GetRecipeAsync(productId, ct);
        return result.IsSuccess ? Ok(result.Value) : NotFound(new { error = result.Error });
    }

    [HttpPut("products/{productId:guid}/recipe/{ingredientId:guid}")]
    public async Task<IActionResult> SetLine(Guid productId, Guid ingredientId, [FromBody] RecipeLineRequest request, CancellationToken ct)
    {
        if (_currentUser.UserId is not { } userId) return Unauthorized();
        var result = await _handler.SetRecipeLineAsync(productId, ingredientId, request.Quantity, userId, ct);
        return result.IsSuccess ? Ok(result.Value) : BadRequest(new { error = result.Error });
    }

    [HttpDelete("products/{productId:guid}/recipe/{ingredientId:guid}")]
    public async Task<IActionResult> RemoveLine(Guid productId, Guid ingredientId, CancellationToken ct)
    {
        if (_currentUser.UserId is not { } userId) return Unauthorized();
        var result = await _handler.RemoveRecipeLineAsync(productId, ingredientId, userId, ct);
        return result.IsSuccess ? Ok(result.Value) : BadRequest(new { error = result.Error });
    }
}
