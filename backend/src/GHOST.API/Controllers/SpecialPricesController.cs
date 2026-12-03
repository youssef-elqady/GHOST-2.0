using GHOST.API.Security;
using GHOST.Application.Abstractions.CurrentUser;
using GHOST.Application.SpecialPrices;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using GHOST.Domain.Common;

namespace GHOST.API.Controllers;

/// <summary>The special price list and the daily uses. Admin only: staff never see any of this.</summary>
[ApiController]
[Authorize(Policy = AuthorizationPolicies.AdminOnly)]
[Route("api/special-prices")]
public sealed class SpecialPricesController : ControllerBase
{
    private readonly SpecialPricesHandler _handler;
    private readonly ICurrentUser _currentUser;

    public SpecialPricesController(SpecialPricesHandler handler, ICurrentUser currentUser)
    {
        _handler = handler;
        _currentUser = currentUser;
    }

    public sealed record SetProductRequest(decimal? SpecialPrice);
    public sealed record SetRateRequest(decimal? SpecialHourlyRate);

    [HttpGet]
    public async Task<IActionResult> List(CancellationToken ct) => Ok(await _handler.ListAsync(ct));

    [HttpPut("products/{productId:guid}")]
    public async Task<IActionResult> SetProduct(Guid productId, [FromBody] SetProductRequest request, CancellationToken ct)
    {
        if (_currentUser.UserId is not { } adminId) return Unauthorized();
        var result = await _handler.SetProductAsync(productId, request.SpecialPrice, adminId, ct);
        return result.IsSuccess ? Ok(result.Value) : BadRequest(new { error = result.Error });
    }

    [HttpPut("device-rates/{rateId:guid}")]
    public async Task<IActionResult> SetRate(Guid rateId, [FromBody] SetRateRequest request, CancellationToken ct)
    {
        if (_currentUser.UserId is not { } adminId) return Unauthorized();
        var result = await _handler.SetRateAsync(rateId, request.SpecialHourlyRate, adminId, ct);
        return result.IsSuccess ? Ok(result.Value) : BadRequest(new { error = result.Error });
    }

    [HttpGet("uses")]
    public async Task<IActionResult> Uses([FromQuery] string? date, CancellationToken ct)
    {
        var result = await _handler.UsesAsync(date, GhostClock.UtcNow, ct);
        return result.IsSuccess ? Ok(result.Value) : BadRequest(new { error = result.Error });
    }
}
