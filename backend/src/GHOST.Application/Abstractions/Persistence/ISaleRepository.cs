using GHOST.Domain.Entities;
using GHOST.Domain.Enums;

namespace GHOST.Application.Abstractions.Persistence;

public interface ISaleRepository
{
    Task<Sale?> GetAsync(Guid id, CancellationToken cancellationToken = default);

    Task<Sale?> GetByIdempotencyKeyAsync(string key, CancellationToken cancellationToken = default);

    /// <summary>True when an invoice covers this session. A refunded invoice counts: the session is never invoiced again.</summary>
    Task<bool> SessionIsInvoicedAsync(Guid sessionId, CancellationToken cancellationToken = default);

    /// <summary>Next gap-tolerant invoice number from the database sequence, e.g. GS-2026-00001.</summary>
    Task<string> NextInvoiceNumberAsync(DateTimeOffset now, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<Sale>> ListAsync(
        Guid? shiftId,
        SaleStatus? status,
        Guid? createdById,
        CancellationToken cancellationToken = default);

    /// <summary>One page of invoices (newest first) and the total count. Read-only; the default falls back to the capped list.</summary>
    async Task<(IReadOnlyList<Sale> Items, int Total)> ListPageAsync(
        Guid? shiftId, SaleStatus? status, Guid? createdById, int skip, int take,
        string? search = null, DateTimeOffset? from = null, DateTimeOffset? to = null, CancellationToken cancellationToken = default)
    {
        IEnumerable<Sale> all = await ListAsync(shiftId, status, createdById, cancellationToken);
        if (!string.IsNullOrWhiteSpace(search)) all = all.Where(s => s.InvoiceNumber.Contains(search.Trim(), StringComparison.OrdinalIgnoreCase));
        if (from is not null) all = all.Where(s => s.CreatedAt >= from);
        if (to is not null) all = all.Where(s => s.CreatedAt < to);
        var list = all.ToList();
        return (list.Skip(skip).Take(take).ToList(), list.Count);
    }

    Task AddAsync(Sale sale, CancellationToken cancellationToken = default);
}
