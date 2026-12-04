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

    public sealed record CreateIngredientRequest(string? Name, string? Unit, GHOST.Domain.Enums.IngredientUnitKind? UnitKind = null);
    public sealed record DefineIngredientUnitRequest(GHOST.Domain.Enums.IngredientUnitKind Kind, string? PackName, decimal? PackSize);
    public sealed record RecipeLineRequest(decimal Quantity);

    [HttpPost("ingredients")]
    public async Task<IActionResult> CreateIngredient([FromBody] CreateIngredientRequest request, CancellationToken ct)
    {
        if (_currentUser.UserId is not { } userId) return Unauthorized();
        var result = await _handler.CreateIngredientAsync(request.Name, request.Unit, userId, ct, request.UnitKind);
        return result.IsSuccess ? Ok(result.Value) : BadRequest(new { error = result.Error });
    }

    /// <summary>The ingredients module: every ingredient with its unit, pack, stock, cost and where it is used.</summary>
    [HttpGet("ingredients")]
    public async Task<IActionResult> ListIngredients(CancellationToken ct) => Ok(await _handler.ListIngredientsAsync(ct));

    /// <summary>The drinks that use one ingredient, with the amount per serving and its cost.</summary>
    [HttpGet("ingredients/{ingredientId:guid}/usage")]
    public async Task<IActionResult> IngredientUsage(Guid ingredientId, CancellationToken ct)
    {
        var result = await _handler.GetIngredientUsageAsync(ingredientId, ct);
        return result.IsSuccess ? Ok(result.Value) : NotFound(new { error = result.Error });
    }

    /// <summary>
    /// The movement ledger of one ingredient, newest first, with the stored running balance. Optional range: from (inclusive), to (exclusive).
    /// Read-only: the history is append-only and nothing here can change it.
    /// </summary>
    [HttpGet("ingredients/{ingredientId:guid}/ledger")]
    public async Task<IActionResult> IngredientLedger(
        Guid ingredientId,
        [FromServices] GHOST.Application.Inventory.IngredientLedgerHandler ledger,
        [FromQuery] DateTimeOffset? from,
        [FromQuery] DateTimeOffset? to,
        CancellationToken ct)
    {
        var result = await ledger.GetAsync(ingredientId, from, to, ct);
        return result is null ? NotFound(new { error = "Ingredient was not found." }) : Ok(result);
    }

    /// <summary>How an ingredient is measured (weight, volume, piece) and its pack.</summary>
    [HttpPut("ingredients/{ingredientId:guid}/unit")]
    public async Task<IActionResult> SetIngredientUnit(Guid ingredientId, [FromBody] DefineIngredientUnitRequest request, CancellationToken ct)
    {
        if (_currentUser.UserId is not { } userId) return Unauthorized();
        var result = await _handler.SetIngredientUnitAsync(ingredientId, request.Kind, request.PackName, request.PackSize, userId, ct);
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
