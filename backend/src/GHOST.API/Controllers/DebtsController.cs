using GHOST.API.Contracts;
using GHOST.API.Security;
using GHOST.Application.Abstractions.CurrentUser;
using GHOST.Application.Debts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GHOST.API.Controllers;

/// <summary>People who owe the venue money for the unpaid part of an invoice. Admin only: staff never see names or totals.</summary>
[ApiController]
[Authorize(Policy = AuthorizationPolicies.AdminOnly)]
[Route("api/debts")]
public sealed class DebtsController : ControllerBase
{
    private readonly DebtsHandler _handler;
    private readonly IPeopleDebtQueries _people;
    private readonly PeopleDebtPaymentHandler _peoplePay;
    private readonly ICurrentUser _currentUser;

    public DebtsController(DebtsHandler handler, IPeopleDebtQueries people, PeopleDebtPaymentHandler peoplePay, ICurrentUser currentUser)
    {
        _handler = handler;
        _people = people;
        _peoplePay = peoplePay;
        _currentUser = currentUser;
    }

    public sealed record RecordDebtPaymentRequest(decimal? Amount, string? Note, string? IdempotencyKey, Guid? ShiftId = null);

    public sealed record PayPersonRequest(string? Key, decimal? Amount, string? Note, string? IdempotencyKey, decimal? ExpectedRemaining = null);

    [HttpGet]
    public async Task<IActionResult> List([FromQuery] string? status, [FromQuery] string? search, CancellationToken ct)
        => Ok(await _handler.ListAsync(status, search, ct));

    /// <summary>Paying one person: the amount clears their oldest source first, and every source stays traceable.</summary>
    [HttpPost("people/payments")]
    public async Task<IActionResult> PayPerson([FromBody] PayPersonRequest request, CancellationToken ct)
    {
        if (_currentUser.UserId is not { } adminId)
            return Unauthorized();
        if (request.Amount is not { } amount)
            return RequestField.Missing("amount");
        var result = await _peoplePay.PayAsync(
            new PayPersonDebtCommand(request.Key ?? string.Empty, amount, adminId, request.Note, request.IdempotencyKey, request.ExpectedRemaining), ct);
        return result.IsSuccess ? StatusCode(StatusCodes.Status201Created, result.Value) : BadRequest(new { error = result.Error });
    }

    /// <summary>Every person who owes, with one total over every source and the breakdown under it.</summary>
    [HttpGet("people")]
    public async Task<IActionResult> People([FromQuery] string? search, CancellationToken ct)
        => Ok(await _people.ListAsync(search, ct));

    [HttpGet("{saleId:guid}")]
    public async Task<IActionResult> Get(Guid saleId, CancellationToken ct)
    {
        var detail = await _handler.GetAsync(saleId, ct);
        return detail is null ? NotFound(new { error = "Debt was not found." }) : Ok(detail);
    }

    [HttpPost("{saleId:guid}/payments")]
    public async Task<IActionResult> RecordPayment(Guid saleId, [FromBody] RecordDebtPaymentRequest request, CancellationToken ct)
    {
        if (_currentUser.UserId is not { } adminId)
            return Unauthorized();
        if (request.Amount is not { } amount)
            return RequestField.Missing("amount");
        var result = await _handler.RecordPaymentAsync(new RecordDebtPaymentCommand(saleId, amount, adminId, request.Note, request.IdempotencyKey, request.ShiftId), ct);
        return result.IsSuccess ? StatusCode(StatusCodes.Status201Created, result.Value) : BadRequest(new { error = result.Error });
    }
}
