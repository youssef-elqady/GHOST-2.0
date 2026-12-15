using GHOST.API.Contracts;
using GHOST.API.Security;
using GHOST.Application.Abstractions.CurrentUser;
using GHOST.Application.Inventory;
using GHOST.Domain.Enums;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GHOST.API.Controllers;

/// <summary>Staff record received goods on their own open shift; Admin approves or rejects.</summary>
[ApiController]
[Authorize(Policy = AuthorizationPolicies.StaffOrAdmin)]
[Route("api/stock-receipts")]
public sealed class StockReceiptsController : ControllerBase
{
    private readonly StockReceiptHandler _handler;
    private readonly GHOST.Application.Abstractions.Persistence.IDeadlockRetryRunner _retry;
    private readonly ShiftAccess _shiftAccess;
    private readonly ICurrentUser _currentUser;

    public StockReceiptsController(StockReceiptHandler handler, ShiftAccess shiftAccess, ICurrentUser currentUser, GHOST.Application.Abstractions.Persistence.IDeadlockRetryRunner retry)
    {
        _retry = retry;
        _handler = handler;
        _shiftAccess = shiftAccess;
        _currentUser = currentUser;
    }

    /// <summary>Packs + PackCost receives by the carton; Quantity + TotalCost receives a net weighed quantity at the total paid.</summary>
    public sealed record ReceiptLineRequest(Guid? ProductId, decimal? Quantity, decimal? UnitCost, DateOnly? ExpiryDate,
        decimal? Packs = null, decimal? PackCost = null, decimal? TotalCost = null);

    public sealed record CreateReceiptRequest(Guid? ShiftId, string? SupplierName, List<ReceiptLineRequest>? Items, string? InvoiceReference = null, string? Notes = null, string? IdempotencyKey = null, bool? OnCredit = null, bool? IsOpening = null, string? PaymentTerms = null);

    public sealed record RejectReceiptRequest(string? Reason, ReceiptRejectionOutcome? Outcome, Guid? CashReturnShiftId);

    [HttpPost]
    public async Task<IActionResult> Create([FromBody] CreateReceiptRequest request, CancellationToken cancellationToken)
    {
        if (_currentUser.UserId is not { } actorId)
            return Unauthorized();

        // A missing member is the caller's mistake, so it is answered before the shift check can turn it into a 403.
        if (request.ShiftId is not { } shiftId)
            return RequestField.Missing("shiftId");

        var requestedLines = request.Items ?? new();
        var lines = new List<ReceiptLineInput>(requestedLines.Count);
        for (var i = 0; i < requestedLines.Count; i++)
        {
            if (requestedLines[i].ProductId is not { } productId)
                return RequestField.Missing($"items[{i}].productId");
            if (requestedLines[i].Quantity is not { } lineQuantity)
                return RequestField.Missing($"items[{i}].quantity");
            // Zero cost is a real answer for an opening balance, so only its presence is decided here.
            if (requestedLines[i].UnitCost is not { } unitCost)
                return RequestField.Missing($"items[{i}].unitCost");
            lines.Add(new ReceiptLineInput(productId, lineQuantity, unitCost, requestedLines[i].ExpiryDate,
                requestedLines[i].Packs, requestedLines[i].PackCost, requestedLines[i].TotalCost));
        }

        if (!await _shiftAccess.CanOperateOnShiftAsync(shiftId, cancellationToken))
            return Forbid();

        // A key is required over HTTP so a double tap or a retry after a timeout cannot record the delivery twice.
        if (string.IsNullOrWhiteSpace(request.IdempotencyKey))
            return BadRequest(new { error = "An idempotency key is required for a stock receipt." });

        // Where the money came from (owner, 13 Dec 2026): the drawer, the venue's safe, or the supplier's account. One mode
        // per receipt, and a value this API does not know is a client mistake rather than a silent cash purchase.
        StockReceiptPaymentTerms? paymentTerms = null;
        if (!string.IsNullOrWhiteSpace(request.PaymentTerms))
        {
            if (!Enum.TryParse<StockReceiptPaymentTerms>(request.PaymentTerms.Trim(), ignoreCase: true, out var parsed)
                || !Enum.IsDefined(parsed))
                return BadRequest(new { error = "Unknown payment terms. Use PaidInCash, PaidFromTreasury, OnCredit or Opening." });
            paymentTerms = parsed;
        }

        // Sending both the mode and a flag that disagrees with it is refused rather than guessed at.
        if (paymentTerms is { } chosen
            && ((request.OnCredit == true && chosen != StockReceiptPaymentTerms.OnCredit)
                || (request.IsOpening == true && chosen != StockReceiptPaymentTerms.Opening)))
            return BadRequest(new { error = "A receipt has one payment mode. Send the payment mode or the older flag, not both." });

        // A credit purchase is owed to a named supplier: no blank name, no placeholder.
        var onCredit = paymentTerms is { } stated ? stated == StockReceiptPaymentTerms.OnCredit : request.OnCredit ?? !_currentUser.IsAdmin;
        // An opening balance is the owner's own count: only an Admin records one, and it is never a credit purchase.
        var isOpening = paymentTerms == StockReceiptPaymentTerms.Opening || (paymentTerms is null && request.IsOpening == true);
        if (isOpening && !_currentUser.IsAdmin)
            return Forbid();
        if (isOpening && onCredit)
            return BadRequest(new { error = "An opening balance is neither cash nor credit." });
        // The safe is the owner's money, not the shift's: only an Admin pays from it. Staff keep the drawer and the
        // supplier's account they already have (owner, 13 Dec 2026: "والستاف يقدر يضيف عادي زي ما قولنا").
        if (paymentTerms == StockReceiptPaymentTerms.PaidFromTreasury && !_currentUser.IsAdmin)
            return Forbid();
        if (onCredit && string.IsNullOrWhiteSpace(request.SupplierName))
            return BadRequest(new { error = "A credit purchase needs a supplier name." });

        var command = new CreateReceiptCommand(
                shiftId,
                actorId,
                request.SupplierName,
                lines,
                request.InvoiceReference,
                request.Notes,
                request.IdempotencyKey,
                // Payment mode is explicit. A client that sends nothing keeps the old behaviour: staff on credit (owed on the
                // supplier's account, nothing leaves the drawer), admin paid in cash. Staff may choose cash from the drawer
                // (decision 2 Dec); the item is always a chosen product, never a free-text expense. The admin may also pay
                // from the venue's safe (owner, 13 Dec 2026).
                onCredit,
                isOpening,
                paymentTerms);

        GHOST.Application.Common.Result.Result<ReceiptDto> result;
        try
        {
            result = await _retry.RunAsync<StockReceiptHandler, GHOST.Application.Common.Result.Result<ReceiptDto>>(
                "StockReceipt.Create", request.IdempotencyKey, (handler, ct) => handler.CreateAsync(command, ct), cancellationToken);
        }
        catch (GHOST.Application.Common.Exceptions.PersistenceConflictException exception)
        {
            return Conflict(new { error = exception.Message });
        }

        return result.IsSuccess
            ? StatusCode(StatusCodes.Status201Created, result.Value)
            : BadRequest(new { error = result.Error });
    }

    /// <summary>Staff see only their own receipts; Admin sees all and can filter by status.</summary>
    [HttpGet]
    public async Task<IActionResult> List([FromQuery] StockReceiptStatus? status, CancellationToken cancellationToken)
    {
        if (_currentUser.UserId is not { } actorId)
            return Unauthorized();

        return Ok(await _handler.ListAsync(status, _currentUser.IsAdmin ? null : actorId, cancellationToken));
    }

    [HttpPost("{id:guid}/approve")]
    [Authorize(Policy = AuthorizationPolicies.AdminOnly)]
    public async Task<IActionResult> Approve(Guid id, CancellationToken cancellationToken)
    {
        if (_currentUser.UserId is not { } adminId)
            return Unauthorized();

        var result = await _handler.ApproveAsync(id, adminId, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : BadRequest(new { error = result.Error });
    }

    [HttpPost("{id:guid}/reject")]
    [Authorize(Policy = AuthorizationPolicies.AdminOnly)]
    public async Task<IActionResult> Reject(Guid id, [FromBody] RejectReceiptRequest request, CancellationToken cancellationToken)
    {
        if (_currentUser.UserId is not { } adminId)
            return Unauthorized();

        // Absent used to bind 0, which is not one of the two outcomes: the money would have moved with no decision made.
        if (request.Outcome is not { } outcome)
            return RequestField.Missing("outcome");

        var result = await _handler.RejectAsync(
            new RejectReceiptCommand(id, adminId, request.Reason ?? string.Empty, outcome, request.CashReturnShiftId),
            cancellationToken);

        return result.IsSuccess ? Ok(result.Value) : BadRequest(new { error = result.Error });
    }
}
