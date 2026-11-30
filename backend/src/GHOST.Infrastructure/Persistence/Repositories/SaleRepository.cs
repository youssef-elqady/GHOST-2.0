using GHOST.Application.Abstractions.Persistence;
using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace GHOST.Infrastructure.Persistence.Repositories;

public sealed class SaleRepository : ISaleRepository
{
    public const string InvoiceSequence = "InvoiceNumbers";

    private readonly GHOSTDbContext _db;

    public SaleRepository(GHOSTDbContext db) => _db = db;

    private IQueryable<Sale> WithChildren() => _db.Sales
        .Include(s => s.Items)
        .Include(s => s.Payments)
        .Include(s => s.Refunds)
        .AsSplitQuery();

    public Task<Sale?> GetAsync(Guid id, CancellationToken cancellationToken = default)
        => WithChildren().FirstOrDefaultAsync(s => s.Id == id, cancellationToken);

    public Task<Sale?> GetByIdempotencyKeyAsync(string key, CancellationToken cancellationToken = default)
        => WithChildren().FirstOrDefaultAsync(s => s.IdempotencyKey == key, cancellationToken);

    public Task<bool> SessionIsInvoicedAsync(Guid sessionId, CancellationToken cancellationToken = default)
        => _db.Sales.AnyAsync(
            s => s.SessionId == sessionId && s.Status != SaleStatus.Voided, // a refunded invoice still counts: the session is not invoiced again (decision Nov 25)
            cancellationToken);

    public async Task<string> NextInvoiceNumberAsync(DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        var next = await SqlSequence.NextValueAsync(_db.Database, SqlSequence.InvoiceNumbers, cancellationToken);

        return $"GS-{now.Year}-{next:D5}";
    }

    public async Task<IReadOnlyList<Sale>> ListAsync(
        Guid? shiftId,
        SaleStatus? status,
        Guid? createdById,
        CancellationToken cancellationToken = default)
    {
        var query = _db.Sales.AsNoTracking().Include(s => s.Items).Include(s => s.Payments).Include(s => s.Refunds).AsSplitQuery().AsQueryable();
        if (shiftId is not null) query = query.Where(s => s.ShiftId == shiftId);
        if (status is not null) query = query.Where(s => s.Status == status);
        if (createdById is not null) query = query.Where(s => s.CreatedById == createdById);

        return await query.OrderByDescending(s => s.CreatedAt).Take(200).ToListAsync(cancellationToken);
    }

    public async Task AddAsync(Sale sale, CancellationToken cancellationToken = default)
        => await _db.Sales.AddAsync(sale, cancellationToken);

    public async Task<(IReadOnlyList<Sale> Items, int Total)> ListPageAsync(
        Guid? shiftId, SaleStatus? status, Guid? createdById, int skip, int take,
        string? search = null, DateTimeOffset? from = null, DateTimeOffset? to = null, CancellationToken cancellationToken = default)
    {
        var filter = _db.Sales.AsNoTracking().AsQueryable();
        if (shiftId is not null) filter = filter.Where(s => s.ShiftId == shiftId);
        if (status is not null) filter = filter.Where(s => s.Status == status);
        if (createdById is not null) filter = filter.Where(s => s.CreatedById == createdById);
        if (!string.IsNullOrWhiteSpace(search)) { var term = search.Trim(); filter = filter.Where(s => s.InvoiceNumber.Contains(term)); }
        if (from is not null) filter = filter.Where(s => s.CreatedAt >= from);
        if (to is not null) filter = filter.Where(s => s.CreatedAt < to);
        var total = await filter.CountAsync(cancellationToken);
        var ids = await filter.OrderByDescending(s => s.CreatedAt).ThenBy(s => s.Id).Skip(skip).Take(take).Select(s => s.Id).ToListAsync(cancellationToken);
        var items = await _db.Sales.AsNoTracking().Include(s => s.Items).Include(s => s.Payments).Include(s => s.Refunds).AsSplitQuery()
            .Where(s => ids.Contains(s.Id)).OrderByDescending(s => s.CreatedAt).ThenBy(s => s.Id).ToListAsync(cancellationToken);
        return (items, total);
    }
}
