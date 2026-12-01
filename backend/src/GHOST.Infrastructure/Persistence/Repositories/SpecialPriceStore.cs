using GHOST.Application.SpecialPrices;
using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Infrastructure.Identity;
using Microsoft.EntityFrameworkCore;

namespace GHOST.Infrastructure.Persistence.Repositories;

public sealed class SpecialPriceStore : ISpecialPriceStore
{
    private readonly GHOSTDbContext _db;
    public SpecialPriceStore(GHOSTDbContext db) => _db = db;

    public async Task<IReadOnlyList<SpecialProductRow>> ListProductsAsync(CancellationToken cancellationToken = default)
        => await _db.Products.AsNoTracking().Where(p => p.Status == ProductStatus.Active).OrderBy(p => p.Name)
            .Select(p => new SpecialProductRow(p.Id, p.Name, p.SalePrice, p.SpecialPrice)).ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<SpecialRateRow>> ListRatesAsync(CancellationToken cancellationToken = default)
    {
        var devices = await _db.Devices.AsNoTracking().Include(d => d.Rates).Where(d => d.IsActive).OrderBy(d => d.Name).ToListAsync(cancellationToken);
        return devices.SelectMany(d => d.Rates.OrderBy(r => r.PlayType).Select(r => new SpecialRateRow(r.Id, d.Name, r.PlayType.ToString(), r.HourlyRate, r.SpecialHourlyRate))).ToList();
    }

    public Task<Product?> GetProductAsync(Guid productId, CancellationToken cancellationToken = default)
        => _db.Products.FirstOrDefaultAsync(p => p.Id == productId, cancellationToken);

    public Task<DeviceRate?> GetRateAsync(Guid rateId, CancellationToken cancellationToken = default)
        => _db.DeviceRates.FirstOrDefaultAsync(r => r.Id == rateId, cancellationToken);

    public async Task<string> DeviceNameForRateAsync(Guid deviceId, CancellationToken cancellationToken = default)
        => await _db.Devices.AsNoTracking().Where(d => d.Id == deviceId).Select(d => d.Name).FirstOrDefaultAsync(cancellationToken) ?? string.Empty;

    public async Task<IReadOnlyList<SpecialUse>> UsesBetweenAsync(DateTimeOffset fromInclusive, DateTimeOffset toExclusive, CancellationToken cancellationToken = default)
    {
        var sales = await _db.Sales.AsNoTracking()
            .Where(s => s.IsSpecialPrice && s.Status != SaleStatus.Draft && s.Status != SaleStatus.Voided && s.CreatedAt >= fromInclusive && s.CreatedAt < toExclusive)
            .OrderBy(s => s.CreatedAt).ToListAsync(cancellationToken);
        var customerIds = sales.Where(s => s.CustomerId != null).Select(s => s.CustomerId!.Value).Distinct().ToList();
        var userIds = sales.Select(s => s.CreatedById).Distinct().ToList();
        var customers = await _db.Customers.AsNoTracking().Where(c => customerIds.Contains(c.Id)).ToDictionaryAsync(c => c.Id, c => c.Name, cancellationToken);
        var users = await _db.Set<ApplicationUser>().AsNoTracking().Where(u => userIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName, cancellationToken);
        return sales.Select(s => new SpecialUse(s.Id, s.InvoiceNumber, s.CreatedAt,
            s.CustomerId is { } c ? customers.GetValueOrDefault(c, string.Empty) : string.Empty,
            users.GetValueOrDefault(s.CreatedById), s.Total, s.SpecialPriceDifference)).ToList();
    }
}
