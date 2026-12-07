using GHOST.API.Contracts;
using GHOST.API.Security;
using GHOST.Application.Abstractions.CurrentUser;
using GHOST.Application.Inventory;
using GHOST.Domain.Enums;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GHOST.API.Controllers;

/// <summary>
/// Product catalog and stock. Staff can read, quick-add (price pending) and record waste or
/// manual adjustments; Admin prices, enables and records any movement. The actor always comes
/// from the token.
/// </summary>
[ApiController]
[Authorize(Policy = AuthorizationPolicies.StaffOrAdmin)]
[Route("api/products")]
public sealed class ProductsController : ControllerBase
{
    private readonly InventoryHandler _handler;
    private readonly GHOST.Application.Catalog.CatalogHandler _catalog;
    private readonly StocktakeHandler _stocktakeHandler;
    private readonly ICurrentUser _currentUser;
    private readonly GHOST.Application.Catalog.ProductDeletionHandler _deletion;

    public ProductsController(
        InventoryHandler handler,
        GHOST.Application.Catalog.CatalogHandler catalog,
        StocktakeHandler stocktakeHandler,
        GHOST.Application.Catalog.ProductDeletionHandler deletion,
        ICurrentUser currentUser)
    {
        _handler = handler;
        _catalog = catalog;
        _stocktakeHandler = stocktakeHandler;
        _deletion = deletion;
        _currentUser = currentUser;
    }

    public sealed record CreateProductRequest(
        string Name,
        string? Barcode,
        string? Sku,
        string Category,
        string Unit,
        decimal? SalePrice,
        decimal? MinStock,
        decimal? WarningStock,
        bool? TrackStock);

    public sealed record SetStaffPriceRequest(decimal? StaffPrice);

    public sealed record TrackStockRequest(bool? Track);

    public sealed record RenameProductRequest(string? Name);

    public sealed record SetPriceRequest(decimal? Price, string? Reason);

    public sealed record AdjustStockRequest(
        StockMovementType? Type,
        decimal? Quantity,
        decimal? UnitCost,
        Guid? ShiftId,
        string? Reason);

    [HttpGet]
    public async Task<IActionResult> List(
        [FromQuery] ProductStatus? status,
        [FromQuery] string? search,
        [FromQuery] bool receivable = false,
        [FromQuery] bool pos = false,
        [FromQuery] bool includeIngredients = false,
        CancellationToken cancellationToken = default)
        => Ok((await _handler.ListAsync(status, search, cancellationToken, receivable, includePendingPricing: pos, includeIngredients: includeIngredients)).Select(p => p.ForCaller(_currentUser.IsAdmin)).ToList());

    /// <summary>
    /// What the staff card shows: how this drink is made and what goes into one serving.
    /// Built so a Staff token can read it: no cost, no margin.
    /// </summary>
    [HttpGet("{id:guid}/card")]
    public async Task<IActionResult> Card(Guid id, CancellationToken cancellationToken)
    {
        var result = await _catalog.GetProductCardAsync(id, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : NotFound(new { error = result.Error });
    }

    [HttpGet("by-barcode/{barcode}")]
    public async Task<IActionResult> GetByBarcode(string barcode, CancellationToken cancellationToken)
    {
        var result = await _handler.GetByBarcodeAsync(barcode, cancellationToken);
        return result.IsSuccess ? Ok(result.Value!.ForCaller(_currentUser.IsAdmin)) : NotFound(new { error = result.Error });
    }

    [HttpPost]
    public async Task<IActionResult> Create(
        [FromBody] CreateProductRequest request,
        CancellationToken cancellationToken)
    {
        if (_currentUser.UserId is not { } actorId)
            return Unauthorized();

        var result = await _handler.CreateProductAsync(
            new CreateProductCommand(
                actorId,
                _currentUser.IsAdmin,
                request.Name,
                request.Barcode,
                request.Sku,
                request.Category,
                request.Unit,
                request.SalePrice,
                request.MinStock,
                request.WarningStock,
                request.TrackStock ?? true),
            cancellationToken);

        return result.IsSuccess
            ? StatusCode(StatusCodes.Status201Created, result.Value)
            : BadRequest(new { error = result.Error });
    }

    [HttpPut("{id:guid}/price")]
    [Authorize(Policy = AuthorizationPolicies.AdminOnly)]
    public async Task<IActionResult> SetPrice(
        Guid id,
        [FromBody] SetPriceRequest request,
        CancellationToken cancellationToken)
    {
        if (_currentUser.UserId is not { } actorId)
            return Unauthorized();

        if (request.Price is not { } price)
            return RequestField.Missing("price");

        var result = await _handler.SetPriceAsync(id, actorId, price, request.Reason, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : BadRequest(new { error = result.Error });
    }

    /// <summary>The price staff are charged when they take this product (like wholesale). Null clears it.</summary>
    [HttpPut("{id:guid}/name")]
    [Authorize(Policy = AuthorizationPolicies.AdminOnly)]
    public async Task<IActionResult> Rename(Guid id, [FromBody] RenameProductRequest request, CancellationToken cancellationToken)
    {
        if (_currentUser.UserId is not { } actorId)
            return Unauthorized();
        var result = await _handler.RenameProductAsync(id, request.Name, actorId, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : BadRequest(new { error = result.Error });
    }

    public sealed record PrepStepsRequest(string? PrepSteps);

    public sealed record PackRequest(string? PackName, decimal? PackSize);

    /// <summary>The Admin says how the item arrives: "كرتونة" of 1000 ml, "شيكارة" of 25 kg. Null clears it.</summary>
    [HttpPut("{id:guid}/pack")]
    [Authorize(Policy = AuthorizationPolicies.AdminOnly)]
    public async Task<IActionResult> SetPack(Guid id, [FromBody] PackRequest request, CancellationToken cancellationToken)
    {
        if (_currentUser.UserId is not { } actorId) return Unauthorized();
        var result = await _handler.SetProductPackAsync(id, request.PackName, request.PackSize, actorId, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : BadRequest(new { error = result.Error });
    }

    [HttpPut("{id:guid}/prep-steps")]
    [Authorize(Policy = AuthorizationPolicies.AdminOnly)]
    public async Task<IActionResult> SetPrepSteps(Guid id, [FromBody] PrepStepsRequest request, CancellationToken cancellationToken)
    {
        if (_currentUser.UserId is not { } actorId)
            return Unauthorized();
        var result = await _handler.SetProductPrepStepsAsync(id, request.PrepSteps, actorId, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : BadRequest(new { error = result.Error });
    }

    [HttpPut("{id:guid}/staff-price")]
    [Authorize(Policy = AuthorizationPolicies.AdminOnly)]
    public async Task<IActionResult> SetStaffPrice(Guid id, [FromBody] SetStaffPriceRequest request, CancellationToken cancellationToken)
    {
        if (_currentUser.UserId is not { } actorId)
            return Unauthorized();

        var result = await _handler.SetStaffPriceAsync(id, actorId, request.StaffPrice, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : BadRequest(new { error = result.Error });
    }

    /// <summary>Deletes a product only when it was never sold, has no stock history and no recipe uses it.</summary>
    [HttpDelete("{id:guid}")]
    [Authorize(Policy = AuthorizationPolicies.AdminOnly)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken cancellationToken)
    {
        if (_currentUser.UserId is not { } actorId)
            return Unauthorized();

        var result = await _deletion.DeleteAsync(id, actorId, cancellationToken);
        return result.IsSuccess ? NoContent() : BadRequest(new { error = result.Error });
    }

    [HttpPost("{id:guid}/enable")]
    [Authorize(Policy = AuthorizationPolicies.AdminOnly)]
    public Task<IActionResult> Enable(Guid id, CancellationToken cancellationToken)
        => SetStatus(id, true, cancellationToken);

    [HttpPost("{id:guid}/disable")]
    [Authorize(Policy = AuthorizationPolicies.AdminOnly)]
    public Task<IActionResult> Disable(Guid id, CancellationToken cancellationToken)
        => SetStatus(id, false, cancellationToken);

    [HttpGet("{id:guid}/movements")]
    public async Task<IActionResult> Movements(
        Guid id,
        [FromQuery] int take = 50,
        CancellationToken cancellationToken = default)
        => Ok((await _handler.GetMovementsAsync(id, take, cancellationToken)).Select(m => m.ForCaller(_currentUser.IsAdmin)).ToList());

    [HttpPost("{id:guid}/movements")]
    public async Task<IActionResult> AdjustStock(
        Guid id,
        [FromBody] AdjustStockRequest request,
        CancellationToken cancellationToken)
    {
        if (_currentUser.UserId is not { } actorId)
            return Unauthorized();

        if (request.Type is not { } type)
            return RequestField.Missing("type");
        if (request.Quantity is not { } quantity)
            return RequestField.Missing("quantity");

        var result = await _handler.AdjustStockAsync(
            new AdjustStockCommand(id, actorId, request.ShiftId, type, quantity,
                request.UnitCost, request.Reason),
            _currentUser.IsAdmin,
            cancellationToken);

        return result.IsSuccess
            ? StatusCode(StatusCodes.Status201Created, result.Value!.ForCaller(_currentUser.IsAdmin))
            : BadRequest(new { error = result.Error });
    }

    /// <summary>Gives a product without a manufacturer barcode its own internal EAN-13.</summary>
    [HttpPost("{id:guid}/barcode")]
    public async Task<IActionResult> GenerateBarcode(Guid id, CancellationToken cancellationToken)
    {
        if (_currentUser.UserId is not { } actorId)
            return Unauthorized();

        var result = await _stocktakeHandler.GenerateBarcodeAsync(id, actorId, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : BadRequest(new { error = result.Error });
    }

    /// <summary>Starts or stops counting the product's own stock row (owner, 6 Dec 2026: the ready products each deduct one unit per sale).</summary>
    public sealed record StockThresholdRequest(decimal? MinStock);

    /// <summary>Owner, 6 Dec 2026: the low-stock threshold per product (10 by default), so "قليل في المخزون" fires at his number.</summary>
    [HttpPost("{id:guid}/stock-threshold")]
    [Authorize(Policy = AuthorizationPolicies.AdminOnly)]
    public async Task<IActionResult> StockThreshold(Guid id, [FromBody] StockThresholdRequest request, CancellationToken cancellationToken)
    {
        if (_currentUser.UserId is not { } actorId)
            return Unauthorized();

        if (request.MinStock is not { } minStock)
            return RequestField.Missing("minStock");

        var result = await _handler.SetStockThresholdAsync(id, minStock, actorId, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : BadRequest(new { error = result.Error });
    }

    [HttpPost("{id:guid}/track-stock")]
    [Authorize(Policy = AuthorizationPolicies.AdminOnly)]
    public async Task<IActionResult> TrackStock(Guid id, [FromBody] TrackStockRequest request, CancellationToken cancellationToken)
    {
        if (_currentUser.UserId is not { } actorId)
            return Unauthorized();

        // Absent used to bind false, which switched stock counting off without anyone asking for it.
        if (request.Track is not { } track)
            return RequestField.Missing("track");

        var result = await _handler.SetTrackStockAsync(id, track, actorId, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : BadRequest(new { error = result.Error });
    }

    private async Task<IActionResult> SetStatus(Guid id, bool enabled, CancellationToken cancellationToken)
    {
        if (_currentUser.UserId is not { } actorId)
            return Unauthorized();

        var result = await _handler.SetStatusAsync(id, actorId, enabled, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : BadRequest(new { error = result.Error });
    }
}
