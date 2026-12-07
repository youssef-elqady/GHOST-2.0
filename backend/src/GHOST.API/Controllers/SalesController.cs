using GHOST.API.Contracts;
using GHOST.API.Security;
using GHOST.Application.Abstractions.CurrentUser;
using GHOST.Application.Sales;
using GHOST.Domain.Enums;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GHOST.API.Controllers;

/// <summary>
/// Point of sale. Staff sell on their own open shift; discounts are Admin only. A refund is Admin only, except the cashier quick refund (own product invoice, own open shift, within 5 minutes).
/// The acting user always comes from the token.
/// </summary>
[ApiController]
[Authorize(Policy = AuthorizationPolicies.StaffOrAdmin)]
[Route("api/sales")]
public sealed class SalesController : ControllerBase
{
    private readonly SaleHandler _handler;
    private readonly GHOST.Application.Abstractions.Persistence.IDeadlockRetryRunner _retry;
    private readonly ShiftAccess _shiftAccess;
    private readonly ICurrentUser _currentUser;
    private readonly GHOST.Application.Reads.ISaleGamingQueries _gaming;

    public SalesController(SaleHandler handler, ShiftAccess shiftAccess, ICurrentUser currentUser, GHOST.Application.Reads.ISaleGamingQueries gaming, GHOST.Application.Abstractions.Persistence.IDeadlockRetryRunner retry)
    {
        _retry = retry;
        _gaming = gaming;
        _handler = handler;
        _shiftAccess = shiftAccess;
        _currentUser = currentUser;
    }

    /// <summary>Discount box visibility for the cashier: Staff see it only when an Admin turned it on.</summary>
    [HttpGet("discount-policy")]
    public async Task<IActionResult> DiscountPolicy(CancellationToken cancellationToken)
        => Ok(await _handler.GetDiscountPolicyAsync(cancellationToken));

    public sealed record CheckoutLine(Guid? ProductId, decimal? Quantity);

    public sealed record CheckoutDiscount(DiscountType? Type, decimal? Value, string? Reason);

    public sealed record CheckoutRequest(
        Guid? ShiftId,
        List<CheckoutLine>? Items,
        Guid? SessionId,
        CheckoutDiscount? Discount,
        string? IdempotencyKey,
        decimal? AmountReceived = null,
        string? CustomerName = null,
        Guid? CustomerId = null,
        bool SpecialPrice = false,
        bool AllowDebt = false,
        // The drinks a cancelled session kept that this invoice charges (owner, 6 Dec 2026).
        List<Guid>? CarriedItemIds = null);

    /// <summary>Whole-invoice refund. ReturnToStock is false unless the Admin explicitly confirms the goods came back and can be sold. CashShiftId is optional and only checked against the Admin's own open shift.</summary>
    public sealed record RefundRequest(string? Reason, bool ReturnToStock = false, Guid? CashShiftId = null);

    public sealed record QuoteRequest(
        Guid? ShiftId,
        List<CheckoutLine>? Items,
        Guid? SessionId,
        CheckoutDiscount? Discount,
        bool SpecialPrice = false,
        List<Guid>? CarriedItemIds = null);

    /// <summary>
    /// F2: the price checkout would charge right now, computed on the server with the checkout's own
    /// rules. Writes nothing. The cashier's preview uses it so the shown total (session charge and
    /// discount included) is the charged total; checkout itself still re-validates everything.
    /// </summary>
    [HttpPost("quote")]
    public async Task<IActionResult> Quote([FromBody] QuoteRequest request, CancellationToken cancellationToken)
    {
        if (_currentUser.UserId is not { } actorId)
            return Unauthorized();

        if (ReadSaleBody(request.ShiftId, request.Items, request.Discount, out var shiftId, out var lines, out var discount) is { } missing)
            return missing;

        if (!await _shiftAccess.CanOperateOnShiftAsync(shiftId, cancellationToken))
            return Forbid();

        var result = await _handler.QuoteAsync(
            new QuoteCommand(
                shiftId,
                actorId,
                _currentUser.IsAdmin,
                lines,
                request.SessionId,
                discount,
                request.SpecialPrice,
                request.CarriedItemIds),
            cancellationToken);

        return result.IsSuccess
            ? Ok(result.Value)
            : BadRequest(new { error = result.Error });
    }

    [HttpPost("checkout")]
    public async Task<IActionResult> Checkout([FromBody] CheckoutRequest request, CancellationToken cancellationToken)
    {
        if (_currentUser.UserId is not { } actorId)
            return Unauthorized();

        // A body that left a member out is the caller's mistake: it is answered before the shift check can turn it into a 403.
        if (ReadSaleBody(request.ShiftId, request.Items, request.Discount, out var shiftId, out var lines, out var discount) is { } missing)
            return missing;

        if (!await _shiftAccess.CanOperateOnShiftAsync(shiftId, cancellationToken))
            return Forbid();

        // Every invoice needs an idempotency key: without one a repeated request (double tap, retry, second client) would
        // be charged twice. The screen always sends one; this closes the same gap for any other caller.
        if (string.IsNullOrWhiteSpace(request.IdempotencyKey))
            return BadRequest(new { error = "An idempotency key is required to record an invoice. Reload the page and try again." });

        var command = new CheckoutCommand(
            shiftId,
            actorId,
            _currentUser.IsAdmin,
            lines,
            request.SessionId,
            discount,
            request.IdempotencyKey,
            request.AmountReceived,
            request.CustomerName,
            request.CustomerId,
            request.SpecialPrice,
            request.AllowDebt,
            request.CarriedItemIds);

        // The whole checkout runs again (new scope, new DbContext, new transaction, same key) only if SQL Server picks it as a deadlock victim.
        GHOST.Application.Common.Result.Result<SaleDto> result;
        try
        {
            result = await _retry.RunAsync<SaleHandler, GHOST.Application.Common.Result.Result<SaleDto>>(
                "Sale.Checkout", request.IdempotencyKey, (handler, ct) => handler.CheckoutCashAsync(command, ct), cancellationToken);
        }
        catch (GHOST.Application.Common.Exceptions.PersistenceConflictException exception)
        {
            return Conflict(new { error = exception.Message });
        }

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
        [FromQuery] int? pageSize = null,
        [FromQuery] string? search = null,
        [FromQuery] DateTimeOffset? from = null,
        [FromQuery] DateTimeOffset? to = null)
    {
        if (_currentUser.UserId is not { } actorId)
            return Unauthorized();

        // Optional paging for the admin list: same rows, same order, plus the total in a header.
        if (page is not null || pageSize is not null)
        {
            var paged = await _handler.ListPageAsync(shiftId, status, _currentUser.IsAdmin ? null : actorId, page ?? 1, pageSize ?? 50, search, from, to, cancellationToken);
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

    /// <summary>Admin only: the part of the play charge that came from movie time. Display only, rounded up once like the session total.</summary>
    [HttpGet("{id:guid}/movie-amount")]
    [Authorize(Policy = AuthorizationPolicies.AdminOnly)]
    public async Task<IActionResult> MovieAmount(Guid id, CancellationToken cancellationToken)
    {
        var gaming = await _gaming.GetAsync(id, cancellationToken);
        var amount = gaming is null ? 0m : GHOST.Domain.Services.SessionBillingCalculator.CalculateTotalAmount(
            gaming.Segments.Where(g => g.PlayType == nameof(GHOST.Domain.Enums.PlayType.Movie) && g.HourlyRate > 0m)
                .Select(g => (TimeSpan.FromSeconds(g.BillableSeconds), g.HourlyRate)));
        return Ok(new { amount });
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
        if (!result.IsSuccess)
            return BadRequest(new { error = result.Error });
        // Play time behind the gaming line, read-only, so the printed invoice can show it.
        return Ok(result.Value! with { Gaming = await _gaming.GetAsync(id, cancellationToken) });
    }

    [HttpPost("{id:guid}/refund")]
    [Authorize(Policy = AuthorizationPolicies.StaffOrAdmin)]
    public async Task<IActionResult> Refund(Guid id, [FromBody] RefundRequest request, CancellationToken cancellationToken)
    {
        if (_currentUser.UserId is not { } adminId)
            return Unauthorized();

        var result = await _handler.RefundAsync(
            id, adminId, request.Reason ?? string.Empty, request.ReturnToStock, request.CashShiftId, cancellationToken, _currentUser.IsAdmin);

        return result.IsSuccess ? Ok(result.Value) : BadRequest(new { error = result.Error });
    }

    /// <summary>
    /// The parts of a quote or a checkout body that the server cannot invent, read once for both endpoints. A line with no
    /// product or no quantity, and a discount box with no type or no value, used to arrive as 0: a sale of nothing, or a
    /// discount of nothing that was silently not applied. Each missing member comes back as a 400 naming it.
    /// </summary>
    private static IActionResult? ReadSaleBody(
        Guid? shiftId,
        List<CheckoutLine>? items,
        CheckoutDiscount? discount,
        out Guid readShiftId,
        out List<SaleLineInput> lines,
        out DiscountRequest? discountRequest)
    {
        readShiftId = shiftId ?? Guid.Empty;
        lines = new List<SaleLineInput>(items?.Count ?? 0);
        discountRequest = null;

        if (shiftId is not { } saleShiftId)
            return RequestField.Missing("shiftId");

        readShiftId = saleShiftId;

        for (var i = 0; i < (items?.Count ?? 0); i++)
        {
            var line = items![i];
            if (line.ProductId is not { } productId)
                return RequestField.Missing($"items[{i}].productId");
            if (line.Quantity is not { } quantity)
                return RequestField.Missing($"items[{i}].quantity");
            lines.Add(new SaleLineInput(productId, quantity));
        }

        if (discount is not null)
        {
            if (discount.Type is not { } type)
                return RequestField.Missing("discount.type");
            if (discount.Value is not { } value)
                return RequestField.Missing("discount.value");
            discountRequest = new DiscountRequest(type, value, discount.Reason);
        }

        return null;
    }
}
