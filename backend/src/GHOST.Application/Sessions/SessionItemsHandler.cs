using System.Text.Json;
using GHOST.Application.Abstractions.Auditing;
using GHOST.Application.Abstractions.Persistence;
using GHOST.Application.Common.Result;
using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Domain.Exceptions;

namespace GHOST.Application.Sessions;

public sealed record SessionItemDto(Guid Id, Guid ProductId, string ProductName, decimal Quantity, decimal UnitPrice, decimal LineTotal, DateTimeOffset AddedAt);

/// <summary>Products attached to a session (running or ended but not yet invoiced). Pricing and stock happen at invoice time.</summary>
public sealed class SessionItemsHandler
{
    private readonly ISessionRepository _sessions;
    private readonly ISessionItemRepository _items;
    private readonly IProductRepository _products;
    private readonly ISaleRepository _sales;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IAuditTrail _audit;

    public SessionItemsHandler(ISessionRepository sessions, ISessionItemRepository items, IProductRepository products, ISaleRepository sales, IUnitOfWork unitOfWork, IAuditTrail audit)
    {
        _sessions = sessions; _items = items; _products = products; _sales = sales; _unitOfWork = unitOfWork; _audit = audit;
    }

    private async Task<string?> CheckSessionOpenAsync(Guid sessionId, CancellationToken ct)
    {
        var session = await _sessions.GetByIdAsync(sessionId, ct);
        if (session is null) return "Session was not found.";
        if (session.Status == SessionStatus.Cancelled) return "This session was cancelled.";
        if (await _sales.SessionIsInvoicedAsync(sessionId, ct)) return "This session is already invoiced; items can no longer be changed.";
        return null;
    }

    public async Task<Result<IReadOnlyList<SessionItemDto>>> ListAsync(Guid sessionId, CancellationToken ct = default)
    {
        if (await _sessions.GetByIdAsync(sessionId, ct) is null)
            return Result<IReadOnlyList<SessionItemDto>>.Failure("Session was not found.");
        var items = await _items.ListActiveAsync(sessionId, ct);
        var products = (await _products.GetManyAsync(items.Select(i => i.ProductId).Distinct().ToList(), ct)).ToDictionary(p => p.Id);
        IReadOnlyList<SessionItemDto> list = items.Where(i => products.ContainsKey(i.ProductId))
            .Select(i => new SessionItemDto(i.Id, i.ProductId, products[i.ProductId].Name, i.Quantity, products[i.ProductId].SalePrice, products[i.ProductId].SalePrice * i.Quantity, i.CreatedAt)).ToList();
        return Result<IReadOnlyList<SessionItemDto>>.Success(list);
    }

    public async Task<Result<SessionItemDto>> AddAsync(Guid sessionId, Guid productId, decimal quantity, Guid actorUserId, CancellationToken ct = default)
    {
        var problem = await CheckSessionOpenAsync(sessionId, ct);
        if (problem is not null) return Result<SessionItemDto>.Failure(problem);

        var product = await _products.GetAsync(productId, ct);
        if (product is null) return Result<SessionItemDto>.Failure("Product was not found.");
        if (product.Status != ProductStatus.Active) return Result<SessionItemDto>.Failure("This product cannot be sold yet.");

        SessionItem item;
        try { item = new SessionItem(sessionId, productId, quantity, actorUserId); }
        catch (BusinessRuleValidationException ex) { return Result<SessionItemDto>.Failure(ex.Message); }

        if (product.TrackStock)
        {
            var already = (await _items.ListActiveAsync(sessionId, ct)).Where(i => i.ProductId == productId).Sum(i => i.Quantity);
            if (already + quantity > product.StockQuantity)
                return Result<SessionItemDto>.Failure("Not enough stock for this product.");
        }

        await _items.AddAsync(item, ct);
        _audit.Record(actorUserId, "Session.ItemAdded", "Session", sessionId.ToString(),
            JsonSerializer.Serialize(new { productId, quantity }));
        await _unitOfWork.SaveChangesAsync(ct);
        return Result<SessionItemDto>.Success(new SessionItemDto(item.Id, productId, product.Name, quantity, product.SalePrice, product.SalePrice * quantity, item.CreatedAt));
    }

    public async Task<Result> RemoveAsync(Guid sessionId, Guid itemId, Guid actorUserId, CancellationToken ct = default)
    {
        var problem = await CheckSessionOpenAsync(sessionId, ct);
        if (problem is not null) return Result.Failure(problem);
        var item = await _items.GetAsync(itemId, ct);
        if (item is null || item.SessionId != sessionId) return Result.Failure("Item was not found on this session.");
        item.Remove(actorUserId);
        _audit.Record(actorUserId, "Session.ItemRemoved", "Session", sessionId.ToString(),
            JsonSerializer.Serialize(new { item.ProductId, item.Quantity }));
        await _unitOfWork.SaveChangesAsync(ct);
        return Result.Success();
    }
}
