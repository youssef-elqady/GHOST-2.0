using GHOST.API.Security;
using GHOST.Application.Suppliers;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GHOST.API.Controllers;

/// <summary>
/// Supplier views over stock receipts. Staff only need the names for the intake picker; every figure is Admin-only.
/// Read-only: nothing here changes a receipt, stock or the drawer.
/// </summary>
[ApiController]
[Authorize(Policy = AuthorizationPolicies.StaffOrAdmin)]
[Route("api/suppliers")]
public sealed class SuppliersController : ControllerBase
{
    private const int MaxRangeDays = 366;

    private readonly ISupplierQueries _queries;

    public SuppliersController(ISupplierQueries queries) => _queries = queries;

    /// <summary>Supplier names already used on receipts, most recent first, for the staff intake picker.</summary>
    [HttpGet("names")]
    public async Task<IActionResult> Names([FromQuery] string? search, [FromQuery] int take = 200, CancellationToken cancellationToken = default)
        => Ok(await _queries.GetNamesAsync(search, take, cancellationToken));

    [HttpGet]
    [Authorize(Policy = AuthorizationPolicies.AdminOnly)]
    public async Task<IActionResult> List(
        [FromQuery] string? search,
        [FromQuery] DateTimeOffset? from,
        [FromQuery] DateTimeOffset? to,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 25,
        CancellationToken cancellationToken = default)
    {
        if (!TryRange(from, to, out var error))
            return BadRequest(new { error });

        return Ok(await _queries.ListAsync(new SupplierListQuery(search, from, to, page, pageSize), cancellationToken));
    }

    /// <summary>One supplier: totals, what was taken product by product, and its receipts (paged).</summary>
    [HttpGet("detail")]
    [Authorize(Policy = AuthorizationPolicies.AdminOnly)]
    public async Task<IActionResult> Detail(
        [FromQuery] string? name,
        [FromQuery] DateTimeOffset? from,
        [FromQuery] DateTimeOffset? to,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 25,
        CancellationToken cancellationToken = default)
    {
        if (!TryRange(from, to, out var error))
            return BadRequest(new { error });

        var detail = await _queries.GetAsync(name, from, to, page, pageSize, cancellationToken);
        return detail is null
            ? NotFound(new { error = "No stock receipt was recorded for this supplier." })
            : Ok(detail);
    }

    private static bool TryRange(DateTimeOffset? from, DateTimeOffset? to, out string? error)
    {
        error = null;
        if (from is null || to is null)
            return true;

        if (from >= to)
        {
            error = "'from' must be before 'to'.";
            return false;
        }

        if (to - from > TimeSpan.FromDays(MaxRangeDays))
        {
            error = $"The range cannot exceed {MaxRangeDays} days.";
            return false;
        }

        return true;
    }
}
