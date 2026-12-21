using GHOST.Domain.Entities;
using GHOST.Domain.Enums;

namespace GHOST.Application.Abstractions.Persistence;

public interface IStockReceiptRepository
{
    Task<StockReceipt?> GetAsync(Guid id, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<StockReceipt>> ListAsync(
        StockReceiptStatus? status,
        Guid? createdById,
        CancellationToken cancellationToken = default);

    Task<StockReceipt?> GetByIdempotencyKeyAsync(Guid createdById, string key, CancellationToken cancellationToken = default);

    /// <summary>
    /// The net of the supplier payments still live on this receipt: the payments linked to it minus their reversal rows.
    /// Zero when nothing is linked, or when every payment has been fully reversed. Read under the rejection's lock so the
    /// number the decision is made on is the number the transaction will still see (QA-AX03, owner 20 Dec 2026).
    /// </summary>
    Task<decimal> NetLivePaymentsOnReceiptAsync(Guid receiptId, CancellationToken cancellationToken = default);

    Task AddAsync(StockReceipt receipt, CancellationToken cancellationToken = default);
}
