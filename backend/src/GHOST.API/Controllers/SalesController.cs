using GHOST.API.Security;
using GHOST.Application.Abstractions.CurrentUser;
using GHOST.Application.Sales;
using GHOST.Domain.Enums;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GHOST.API.Controllers;

/// <summary>
/// Point of sale. Staff sell on their own open shift; discounts and refunds are Admin only.
/// The acting user always comes from the token.
/// </summary>
[ApiController]
[Authorize(Policy = AuthorizationPolicies.StaffOrAdmin)]
[Route("api/sales")]
public sealed class SalesController : ControllerBase
{
    private readonly SaleHandler _handler;
    private readonly ShiftAccess _shiftAccess;
    private readonly ICurrentUser _currentUser;
    private readonly GHOST.Application.Reads.ISaleGamingQueries _gaming;

    public SalesController(SaleHandler handler, ShiftAccess shiftAccess, ICurrentUser currentUser, GHOST.Application.Reads.ISaleGamingQueries gaming)
    {
        _gaming = gaming;
        _handler = handler;
        _shiftAccess = shiftAccess;
        _currentUser = currentUser;
    }

    public sealed record CheckoutLine(Guid ProductId, decimal Quantity);

    public sealed record CheckoutDiscount(DiscountType Type, decimal Value, string? Reason);

    public sealed record CheckoutRequest(
        Guid ShiftId,
        List<CheckoutLine>? Items,
        Guid? SessionId,
        CheckoutDiscount? Discount,
        string? IdempotencyKey);

    /// <summary>Whole-invoice refund. ReturnToStock is false unless the Admin explicitly confirms the goods came back and can be sold. CashShiftId is optional and only checked against the Admin's own open shift.</summary>
    public sealed record RefundRequest(string? Reason, bool ReturnToStock = false, Guid? CashShiftId = null);

    [HttpPost("checkout")]
    public async Task<IActionResult> Checkout([FromBody] CheckoutRequest request, CancellationToken cancellationToken)
    {
        if (_currentUser.UserId is not { } actorId)
            return Unauthorized();

        if (!await _shiftAccess.CanOperateOnShiftAsync(request.ShiftId, cancellationToken))
            return Forbid();

        var result = await _handler.CheckoutCashAsync(
            new CheckoutCommand(
                request.ShiftId,
                actorId,
                _currentUser.IsAdmin,
                (request.Items ?? new()).Select(i => new SaleLineInput(i.ProductId, i.Quantity)).ToList(),
                request.SessionId,
                request.Discount is null
                    ? null
                    : new DiscountRequest(request.Discount.Type, request.Discount.Value, request.Discount.Reason),
                request.IdempotencyKey),
            cancellationToken);

        return result.IsSuccess
            ? StatusCode(StatusCodes.Status201Created, result.Value)
            : BadRequest(new { error = result.Error });
    }

    [HttpGet]
    public async Task<IActionResult> List(
        [FromQuery] Guid? shiftId,
        [FromQuery] SaleStatus? status,
        CancellationToken cancellationToken,
        [FromQuery] int? page = null,
        [FromQuery] int? pageSize = null)
    {
        if (_currentUser.UserId is not { } actorId)
            return Unauthorized();

        // Optional paging for the admin list: same rows, same order, plus the total in a header.
        if (page is not null || pageSize is not null)
        {
            var paged = await _handler.ListPageAsync(shiftId, status, _currentUser.IsAdmin ? null : actorId, page ?? 1, pageSize ?? 50, cancellationToken);
            Response.Headers["X-Total-Count"] = paged.Total.ToString(System.Globalization.CultureInfo.InvariantCulture);
            return Ok(paged.Items);
        }

        // Staff see only invoices they created.
        return Ok(await _handler.ListAsync(shiftId, status, _currentUser.IsAdmin ? null : actorId, cancellationToken));
    }

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> Get(Guid id, CancellationToken cancellationToken)
    {
        var result = await _handler.GetAsync(id, cancellationToken);
        if (!result.IsSuccess)
            return NotFound(new { error = result.Error });

        if (!_currentUser.IsAdmin && result.Value!.CreatedById != _currentUser.UserId)
            return Forbid();

        return Ok(result.Value);
    }

    /// <summary>Play time behind the invoice's gaming line (device, start, end, billable time, rate). Read-only.</summary>
    [HttpGet("{id:guid}/gaming")]
    public async Task<IActionResult> GetGaming(Guid id, CancellationToken cancellationToken)
    {
        var sale = await _handler.GetAsync(id, cancellationToken);
        if (!sale.IsSuccess)
            return NotFound(new { error = sale.Error });
        if (!_currentUser.IsAdmin && sale.Value!.CreatedById != _currentUser.UserId)
            return Forbid();
        var detail = await _gaming.GetAsync(id, cancellationToken);
        return detail is null ? NoContent() : Ok(detail);
    }

    [HttpPost("{id:guid}/print")]
    public async Task<IActionResult> Print(Guid id, CancellationToken cancellationToken)
    {
        if (_currentUser.UserId is not { } actorId)
            return Unauthorized();

        if (!_currentUser.IsAdmin)
        {
            var sale = await _handler.GetAsync(id, cancellationToken);
            if (!sale.IsSuccess)
                return NotFound(new { error = sale.Error });
            if (sale.Value!.CreatedById != actorId)
                return Forbid();
        }

        var result = await _handler.PrintAsync(id, actorId, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : BadRequest(new { error = result.Error });
    }

    [HttpPost("{id:guid}/refund")]
    [Authorize(Policy = AuthorizationPolicies.AdminOnly)]
    public async Task<IActionResult> Refund(Guid id, [FromBody] RefundRequest request, CancellationToken cancellationToken)
    {
        if (_currentUser.UserId is not { } adminId)
            return Unauthorized();

        var result = await _handler.RefundAsync(
            id, adminId, request.Reason ?? string.Empty, request.ReturnToStock, request.CashShiftId, cancellationToken);

        return result.IsSuccess ? Ok(result.Value) : BadRequest(new { error = result.Error });
    }
}
