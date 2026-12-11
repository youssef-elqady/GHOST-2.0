using GHOST.API.Contracts;
using GHOST.API.Security;
using GHOST.Application.Abstractions.CurrentUser;
using GHOST.Application.Debts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GHOST.API.Controllers;

/// <summary>
/// What a named person who is not staff takes - the owner's children (11 Dec 2026). Admin only: it writes a debt on the
/// person and moves cash out of the drawer or goods off the shelf, so it is not a cashier's action.
/// </summary>
[ApiController]
[Authorize(Policy = AuthorizationPolicies.AdminOnly)]
[Route("api/person-takes")]
public sealed class PersonTakesController : ControllerBase
{
    private readonly PersonTakesHandler _handler;
    private readonly ICurrentUser _currentUser;

    public PersonTakesController(PersonTakesHandler handler, ICurrentUser currentUser)
    {
        _handler = handler;
        _currentUser = currentUser;
    }

    public sealed record CashTakeRequest(Guid? CustomerId, string? Name, decimal? Amount, string? Note, string? IdempotencyKey);
    public sealed record GoodsTakeRequest(Guid? CustomerId, string? Name, Guid? ProductId, decimal? Quantity, string? Note, string? IdempotencyKey);

    /// <summary>Cash taken out of the open drawer and recorded on the person's name.</summary>
    [HttpPost("cash")]
    public async Task<IActionResult> Cash([FromBody] CashTakeRequest request, CancellationToken cancellationToken)
    {
        if (_currentUser.UserId is not { } actorId) return Unauthorized();
        if (request.Amount is not { } amount) return RequestField.Missing("amount");

        var result = await _handler.RecordCashAsync(
            new RecordCashTakeCommand(actorId, request.CustomerId, request.Name, amount, request.Note, request.IdempotencyKey),
            cancellationToken);
        return result.IsSuccess
            ? StatusCode(StatusCodes.Status201Created, result.Value)
            : BadRequest(new { error = result.Error });
    }

    /// <summary>Goods taken off the shelf, charged to the person's name at the shelf price.</summary>
    [HttpPost("goods")]
    public async Task<IActionResult> Goods([FromBody] GoodsTakeRequest request, CancellationToken cancellationToken)
    {
        if (_currentUser.UserId is not { } actorId) return Unauthorized();
        if (request.ProductId is not { } productId) return RequestField.Missing("productId");
        if (request.Quantity is not { } quantity) return RequestField.Missing("quantity");

        var result = await _handler.RecordGoodsAsync(
            new RecordGoodsTakeCommand(actorId, request.CustomerId, request.Name, productId, quantity, request.Note, request.IdempotencyKey),
            cancellationToken);
        return result.IsSuccess
            ? StatusCode(StatusCodes.Status201Created, result.Value)
            : BadRequest(new { error = result.Error });
    }
}
