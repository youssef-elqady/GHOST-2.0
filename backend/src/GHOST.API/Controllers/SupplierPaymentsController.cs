using GHOST.API.Contracts;
using GHOST.API.Security;
using GHOST.Application.Abstractions.CurrentUser;
using GHOST.Application.Suppliers;
using GHOST.Domain.Enums;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using GHOST.Domain.Common;

namespace GHOST.API.Controllers;

/// <summary>
/// Payments to suppliers against on-credit receipts, and their reversals. Admin only: staff record what arrived, the admin
/// decides what leaves the shop.
/// </summary>
[ApiController]
[Authorize(Policy = AuthorizationPolicies.AdminOnly)]
[Route("api/supplier-payments")]
public sealed class SupplierPaymentsController : ControllerBase
{
    private readonly SupplierPaymentsHandler _handler;
    private readonly ISupplierQueries _queries;
    private readonly ICurrentUser _currentUser;

    public SupplierPaymentsController(SupplierPaymentsHandler handler, ISupplierQueries queries, ICurrentUser currentUser)
    {
        _handler = handler;
        _queries = queries;
        _currentUser = currentUser;
    }

    public sealed record RecordPaymentRequest(
        string SupplierName,
        decimal? Amount,
        DateTimeOffset? PaidAt,
        MoneySource? Source,
        Guid? ReceiptId,
        string? Note,
        string? IdempotencyKey);

    public sealed record ReversePaymentRequest(string? Reason);

    /// <summary>Balance due per supplier.</summary>
    [HttpGet("balances")]
    public async Task<IActionResult> Balances(CancellationToken cancellationToken)
        => Ok(await _queries.GetBalancesAsync(cancellationToken));

    /// <summary>One supplier's account: balance and every payment, newest first.</summary>
    [HttpGet("account")]
    public async Task<IActionResult> Account([FromQuery] string name, CancellationToken cancellationToken)
    {
        var account = await _queries.GetAccountAsync(name, cancellationToken);
        return account is null ? NotFound(new { error = "No account for this supplier yet." }) : Ok(account);
    }

    [HttpPost]
    public async Task<IActionResult> Record([FromBody] RecordPaymentRequest request, CancellationToken cancellationToken)
    {
        if (_currentUser.UserId is not { } actorId)
            return Unauthorized();

        if (request.Amount is not { } amount)
            return RequestField.Missing("amount");
        // The source says which purse the money left; 0 is not one of the three, and an omitted one used to record a
        // payment that no drawer, no outside purse and no treasury had paid.
        if (request.Source is not { } source)
            return RequestField.Missing("source");

        var result = await _handler.RecordAsync(
            new RecordSupplierPaymentCommand(
                actorId,
                request.SupplierName,
                amount,
                request.PaidAt ?? GhostClock.UtcNow,
                source,
                ShiftId: null,
                request.ReceiptId,
                request.Note,
                request.IdempotencyKey),
            cancellationToken);

        return result.IsSuccess
            ? StatusCode(StatusCodes.Status201Created, result.Value)
            : BadRequest(new { error = result.Error });
    }

    [HttpPost("{id:guid}/reverse")]
    public async Task<IActionResult> Reverse(Guid id, [FromBody] ReversePaymentRequest request, CancellationToken cancellationToken)
    {
        if (_currentUser.UserId is not { } actorId)
            return Unauthorized();

        var result = await _handler.ReverseAsync(new ReverseSupplierPaymentCommand(actorId, id, request.Reason), cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : BadRequest(new { error = result.Error });
    }
}
