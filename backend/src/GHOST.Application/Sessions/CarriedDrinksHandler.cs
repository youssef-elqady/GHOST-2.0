using GHOST.Application.Abstractions.Persistence;
using GHOST.Application.Common.Result;
using GHOST.Domain.Enums;

namespace GHOST.Application.Sessions;

/// <summary>
/// A drink that was on a cancelled session. It keeps its product and quantity, it has never been priced or taken out of
/// stock, and it waits on the till's drinks-only page until a cashier charges it.
/// </summary>
public sealed record CarriedDrinkDto(
    Guid ItemId,
    Guid SessionId,
    Guid? DeviceId,
    Guid ProductId,
    string ProductName,
    decimal Quantity,
    decimal UnitPrice,
    decimal LineTotal,
    DateTimeOffset AddedAt,
    DateTimeOffset SessionStartedAt,
    bool IsSellable);

/// <summary>
/// Owner, 6 Dec 2026: "a cancelled session must not cancel the drinks - move them to the drinks-only page, without a
/// session, the same drinks that were with the session". So cancelling frees the device and keeps the cancellation
/// record, and the drinks stay where they already were: on the session as unpriced items. This handler lists them, and
/// the checkout settles them (marks them charged) in the same transaction as the sale that charges them.
/// </summary>
public sealed class CarriedDrinksHandler
{
    private readonly ISessionItemRepository _items;
    private readonly ISessionRepository _sessions;
    private readonly IProductRepository _products;

    public CarriedDrinksHandler(ISessionItemRepository items, ISessionRepository sessions, IProductRepository products)
    {
        _items = items;
        _sessions = sessions;
        _products = products;
    }

    public async Task<Result<IReadOnlyList<CarriedDrinkDto>>> ListAsync(CancellationToken cancellationToken = default)
    {
        var items = await _items.ListUnchargedFromCancelledAsync(cancellationToken);
        if (items.Count == 0)
            return Result<IReadOnlyList<CarriedDrinkDto>>.Success(Array.Empty<CarriedDrinkDto>());

        var products = (await _products.GetManyAsync(items.Select(i => i.ProductId).Distinct().ToList(), cancellationToken))
            .ToDictionary(p => p.Id);
        var sessions = new Dictionary<Guid, (Guid? DeviceId, DateTimeOffset StartedAt)>();
        foreach (var sessionId in items.Select(i => i.SessionId).Distinct())
        {
            var session = await _sessions.GetByIdAsync(sessionId, cancellationToken);
            if (session is null || session.Status != SessionStatus.Cancelled)
                continue;
            var lastSegment = session.Segments.OrderBy(segment => segment.StartedAt).LastOrDefault();
            sessions[sessionId] = (lastSegment?.DeviceId, session.StartedAt);
        }

        var rows = new List<CarriedDrinkDto>();
        foreach (var item in items)
        {
            if (!sessions.TryGetValue(item.SessionId, out var session))
                continue;
            // A product the Admin removed is not offered for sale: it stays listed (the drink is still owed) but the till
            // shows it as unsellable instead of quietly charging nothing for it.
            products.TryGetValue(item.ProductId, out var product);
            rows.Add(new CarriedDrinkDto(
                item.Id,
                item.SessionId,
                session.DeviceId,
                item.ProductId,
                product?.Name ?? "A product that is no longer on the menu",
                item.Quantity,
                product?.SalePrice ?? 0m,
                (product?.SalePrice ?? 0m) * item.Quantity,
                item.CreatedAt,
                session.StartedAt,
                product is { IsSellable: true }));
        }

        return Result<IReadOnlyList<CarriedDrinkDto>>.Success(rows);
    }
}
