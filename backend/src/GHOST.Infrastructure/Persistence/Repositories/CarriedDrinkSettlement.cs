using GHOST.Application.Abstractions.Persistence;
using GHOST.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace GHOST.Infrastructure.Persistence.Repositories;

public sealed class CarriedDrinkSettlement : ICarriedDrinkSettlement
{
    private readonly GHOSTDbContext _db;

    public CarriedDrinkSettlement(GHOSTDbContext db) => _db = db;

    public async Task<IReadOnlyList<WaitingDrinkDebt>> TakeWaitingDrinksAsync(Guid shiftId, Guid actorUserId, CancellationToken cancellationToken = default)
    {
        var sessions = await _db.Sessions.AsNoTracking()
            .Where(s => s.EndShiftId == shiftId && s.Status == SessionStatus.Cancelled)
            .Select(s => new { s.Id, s.StartShiftId })
            .ToListAsync(cancellationToken);
        if (sessions.Count == 0)
            return Array.Empty<WaitingDrinkDebt>();

        var sessionIds = sessions.Select(s => s.Id).ToList();
        var items = await _db.SessionItems.Where(i => sessionIds.Contains(i.SessionId) && i.RemovedAt == null).ToListAsync(cancellationToken);
        if (items.Count == 0)
            return Array.Empty<WaitingDrinkDebt>();

        var productIds = items.Select(i => i.ProductId).Distinct().ToList();
        var products = await _db.Products.AsNoTracking().Where(p => productIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, cancellationToken);
        var startShiftIds = sessions.Select(s => s.StartShiftId).Distinct().ToList();
        var owners = await _db.Shifts.AsNoTracking().Where(s => startShiftIds.Contains(s.Id)).ToDictionaryAsync(s => s.Id, s => s.StaffUserId, cancellationToken);

        var debts = new List<WaitingDrinkDebt>();
        foreach (var session in sessions)
        {
            if (!owners.TryGetValue(session.StartShiftId, out var owner))
                continue;
            // A drink with no price (removed product) stays on the carried list: it is not turned into a made-up amount.
            var priced = items.Where(i => i.SessionId == session.Id && products.TryGetValue(i.ProductId, out var p) && p.SalePrice > 0).ToList();
            if (priced.Count == 0)
                continue;
            var amount = decimal.Round(priced.Sum(i => products[i.ProductId].SalePrice * i.Quantity), 2);
            var summary = string.Join("، ", priced.Select(i => $"{products[i.ProductId].Name} ×{i.Quantity:0}"));
            foreach (var item in priced)
                item.Remove(actorUserId);
            debts.Add(new WaitingDrinkDebt(session.Id, owner, amount, summary));
        }

        return debts;
    }
}
