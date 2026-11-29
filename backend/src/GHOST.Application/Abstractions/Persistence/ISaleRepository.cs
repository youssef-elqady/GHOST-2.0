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
        Guid? shiftId, SaleStatus? status, Guid? createdById, int skip, int take, CancellationToken cancellationToken = default)
    {
        var all = await ListAsync(shiftId, status, createdById, cancellationToken);
        return (all.Skip(skip).Take(take).ToList(), all.Count);
    }

    Task AddAsync(Sale sale, CancellationToken cancellationToken = default);
}
