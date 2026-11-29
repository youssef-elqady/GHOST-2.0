namespace GHOST.Application.Suppliers;

public sealed record SupplierListQuery(string? Search, DateTimeOffset? From, DateTimeOffset? To, int Page, int PageSize);

/// <summary>One supplier as the admin list shows it. Costs are money already committed on receipts (approved + pending).</summary>
public sealed record SupplierRow(
    string Key,
    string Name,
    bool IsUnassigned,
    int ReceiptCount,
    decimal UnitCount,
    decimal TotalCost,
    decimal ApprovedCost,
    decimal PendingCost,
    decimal RejectedCost,
    int PendingCount,
    int RejectedCount,
    DateTimeOffset? FirstReceivedAt,
    DateTimeOffset? LastReceivedAt);

public sealed record SupplierPage(
    IReadOnlyList<SupplierRow> Items,
    int TotalCount,
    int Page,
    int PageSize,
    decimal TotalCost,
    decimal TotalUnitCount,
    int TotalReceiptCount);

public sealed record SupplierReceiptLine(
    Guid ProductId,
    string ProductName,
    string Unit,
    decimal Quantity,
    decimal UnitCost,
    decimal LineTotal);

public sealed record SupplierReceiptRow(
    Guid Id,
    DateTimeOffset ReceivedAt,
    string? InvoiceReference,
    string Status,
    decimal TotalCost,
    Guid ShiftId,
    string? ReceivedByName,
    string? Notes,
    IReadOnlyList<SupplierReceiptLine> Lines);

/// <summary>What was taken from one supplier, product by product, with the prices actually paid.</summary>
public sealed record SupplierProductRow(
    Guid ProductId,
    string ProductName,
    string Unit,
    decimal Quantity,
    decimal TotalCost,
    decimal AverageUnitCost,
    decimal MinUnitCost,
    decimal MaxUnitCost,
    decimal LastUnitCost,
    DateTimeOffset LastReceivedAt,
    int ReceiptCount);

public sealed record SupplierDetail(
    string Key,
    string Name,
    bool IsUnassigned,
    int ReceiptCount,
    decimal UnitCount,
    decimal TotalCost,
    decimal ApprovedCost,
    decimal PendingCost,
    decimal RejectedCost,
    int PendingCount,
    int RejectedCount,
    DateTimeOffset? FirstReceivedAt,
    DateTimeOffset? LastReceivedAt,
    IReadOnlyList<SupplierProductRow> Products,
    IReadOnlyList<SupplierReceiptRow> Receipts,
    int Page,
    int PageSize);

/// <summary>Read-only supplier views over stock receipts. No writes: receipts stay the only source of intake facts.</summary>
public interface ISupplierQueries
{
    Task<SupplierPage> ListAsync(SupplierListQuery query, CancellationToken cancellationToken = default);

    /// <summary>Supplier names for the staff intake picker, most recently used first.</summary>
    Task<IReadOnlyList<string>> GetNamesAsync(string? search, int take, CancellationToken cancellationToken = default);

    /// <summary>One supplier with its product and receipt breakdown, or null when no receipt matches the name.</summary>
    Task<SupplierDetail?> GetAsync(
        string? name,
        DateTimeOffset? from,
        DateTimeOffset? to,
        int page,
        int pageSize,
        CancellationToken cancellationToken = default);
}
