using GHOST.Application.Suppliers;
using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Infrastructure.Identity;
using Microsoft.EntityFrameworkCore;

namespace GHOST.Infrastructure.Persistence;

/// <summary>
/// Supplier views built from the stock receipts that already exist. Free-text supplier names are grouped with
/// <see cref="SupplierNames"/>; nothing is written and no extra table is needed.
/// </summary>
public sealed class SupplierQueries : ISupplierQueries
{
    /// <summary>Label for receipts where staff left the supplier empty. Kept out of the intake picker.</summary>
    public const string UnassignedName = "بدون مورد";

    private const int MaxPageSize = 100;
    private const int MaxRawNameGroups = 1000;

    private readonly GHOSTDbContext _db;

    public SupplierQueries(GHOSTDbContext db) => _db = db;

    public async Task<SupplierPage> ListAsync(SupplierListQuery query, CancellationToken cancellationToken = default)
    {
        var page = Math.Max(1, query.Page);
        var pageSize = Math.Clamp(query.PageSize <= 0 ? 25 : query.PageSize, 1, MaxPageSize);

        var receipts = InRange(_db.StockReceipts.AsNoTracking(), query.From, query.To);

        // One grouped query for money and dates, one for received quantities. Both are aggregated in SQL.
        var totals = await receipts
            .GroupBy(r => r.SupplierName!.Trim())
            .Select(g => new
            {
                Name = g.Key,
                ReceiptCount = g.Count(),
                ApprovedCost = g.Sum(r => r.Status == StockReceiptStatus.Approved ? r.TotalCost : 0m),
                PendingCost = g.Sum(r => r.Status == StockReceiptStatus.Pending ? r.TotalCost : 0m),
                RejectedCost = g.Sum(r => r.Status == StockReceiptStatus.Rejected ? r.TotalCost : 0m),
                PendingCount = g.Count(r => r.Status == StockReceiptStatus.Pending),
                RejectedCount = g.Count(r => r.Status == StockReceiptStatus.Rejected),
                FirstReceivedAt = (DateTimeOffset?)g.Min(r => r.CreatedAt),
                LastReceivedAt = (DateTimeOffset?)g.Max(r => r.CreatedAt)
            })
            .ToListAsync(cancellationToken);

        var quantities = await receipts
            .Where(r => r.Status != StockReceiptStatus.Rejected)
            .SelectMany(r => r.Items, (r, i) => new { r.SupplierName, i.Quantity })
            .GroupBy(x => x.SupplierName!.Trim())
            .Select(g => new { Name = g.Key, Quantity = g.Sum(x => x.Quantity) })
            .ToListAsync(cancellationToken);

        var quantityByKey = quantities
            .GroupBy(x => SupplierNames.Key(x.Name))
            .ToDictionary(g => g.Key, g => g.Sum(x => x.Quantity));

        var search = SupplierNames.Key(query.Search);

        var rows = totals
            .GroupBy(t => SupplierNames.Key(t.Name))
            .Select(g => new SupplierRow(
                g.Key,
                g.Key.Length == 0
                    ? UnassignedName
                    : SupplierNames.Normalize(g.OrderByDescending(t => t.LastReceivedAt).First().Name) ?? UnassignedName,
                g.Key.Length == 0,
                g.Sum(t => t.ReceiptCount),
                quantityByKey.GetValueOrDefault(g.Key),
                g.Sum(t => t.ApprovedCost) + g.Sum(t => t.PendingCost),
                g.Sum(t => t.ApprovedCost),
                g.Sum(t => t.PendingCost),
                g.Sum(t => t.RejectedCost),
                g.Sum(t => t.PendingCount),
                g.Sum(t => t.RejectedCount),
                g.Min(t => t.FirstReceivedAt),
                g.Max(t => t.LastReceivedAt)))
            .Where(r => search.Length == 0 || SupplierNames.Key(r.Name).Contains(search, StringComparison.Ordinal))
            .OrderByDescending(r => r.LastReceivedAt)
            .ThenBy(r => r.Name, StringComparer.Ordinal)
            .ToList();

        return new SupplierPage(
            rows.Skip((page - 1) * pageSize).Take(pageSize).ToList(),
            rows.Count,
            page,
            pageSize,
            rows.Sum(r => r.TotalCost),
            rows.Sum(r => r.UnitCount),
            rows.Sum(r => r.ReceiptCount));
    }

    public async Task<IReadOnlyList<string>> GetNamesAsync(string? search, int take, CancellationToken cancellationToken = default)
    {
        var limit = Math.Clamp(take <= 0 ? 200 : take, 1, 500);

        var groups = await _db.StockReceipts.AsNoTracking()
            .Where(r => r.SupplierName != null && r.SupplierName.Trim() != "")
            .GroupBy(r => r.SupplierName!.Trim())
            .Select(g => new { Name = g.Key, LastReceivedAt = g.Max(r => r.CreatedAt) })
            .OrderByDescending(x => x.LastReceivedAt)
            .Take(MaxRawNameGroups)
            .ToListAsync(cancellationToken);

        var searchKey = SupplierNames.Key(search);

        return groups
            .GroupBy(x => SupplierNames.Key(x.Name))
            .Select(g => new
            {
                Key = g.Key,
                Name = SupplierNames.Normalize(g.OrderByDescending(x => x.LastReceivedAt).First().Name) ?? string.Empty,
                LastReceivedAt = g.Max(x => x.LastReceivedAt)
            })
            .Where(x => x.Key.Length > 0 && (searchKey.Length == 0 || x.Key.Contains(searchKey, StringComparison.Ordinal)))
            .OrderByDescending(x => x.LastReceivedAt)
            .Take(limit)
            .Select(x => x.Name)
            .ToList();
    }

    public async Task<SupplierDetail?> GetAsync(
        string? name,
        DateTimeOffset? from,
        DateTimeOffset? to,
        int page,
        int pageSize,
        CancellationToken cancellationToken = default)
    {
        var key = SupplierNames.Key(name);
        var pageNo = Math.Max(1, page);
        var size = Math.Clamp(pageSize <= 0 ? 25 : pageSize, 1, MaxPageSize);

        var all = ReceiptsForKey(key);

        // The supplier exists even when the chosen range is empty; only an unknown name is a 404.
        var latestName = await all.OrderByDescending(r => r.CreatedAt).Select(r => r.SupplierName).FirstOrDefaultAsync(cancellationToken);
        var anyReceipt = await all.AnyAsync(cancellationToken);
        if (!anyReceipt)
            return null;

        var receipts = InRange(all, from, to);

        var summary = await receipts
            .Select(r => new { r.TotalCost, r.Status, r.CreatedAt })
            .ToListAsync(cancellationToken);

        var lines = await receipts
            .Where(r => r.Status != StockReceiptStatus.Rejected)
            .SelectMany(r => r.Items, (r, i) => new { r.CreatedAt, i.ProductId, i.Quantity, i.UnitCost })
            .ToListAsync(cancellationToken);

        var totalReceipts = summary.Count;
        var receiptRows = await receipts
            .OrderByDescending(r => r.CreatedAt)
            .ThenBy(r => r.Id)
            .Skip((pageNo - 1) * size)
            .Take(size)
            .Select(r => new
            {
                r.Id,
                r.CreatedAt,
                r.InvoiceReference,
                r.Status,
                r.TotalCost,
                r.ShiftId,
                r.CreatedById,
                r.Notes
            })
            .ToListAsync(cancellationToken);

        var receiptIds = receiptRows.Select(r => r.Id).ToList();
        var pageLines = receiptIds.Count == 0
            ? new List<ReceiptLineProjection>()
            : (await _db.Set<StockReceiptItem>().AsNoTracking()
                .Where(i => receiptIds.Contains(i.ReceiptId))
                .Select(i => new ReceiptLineProjection(i.ReceiptId, i.ProductId, i.Quantity, i.UnitCost))
                .ToListAsync(cancellationToken));

        var productIds = lines.Select(l => l.ProductId)
            .Union(pageLines.Select(l => l.ProductId))
            .Distinct()
            .ToList();
        var products = productIds.Count == 0
            ? new Dictionary<Guid, (string Name, string Unit)>()
            : await _db.Products.AsNoTracking()
                .Where(p => productIds.Contains(p.Id))
                .Select(p => new { p.Id, p.Name, p.Unit })
                .ToDictionaryAsync(p => p.Id, p => (p.Name, p.Unit), cancellationToken);

        var staffIds = receiptRows.Select(r => r.CreatedById).Distinct().ToList();
        var staffNames = staffIds.Count == 0
            ? new Dictionary<Guid, string>()
            : await _db.Set<ApplicationUser>().AsNoTracking()
                .Where(u => staffIds.Contains(u.Id))
                .ToDictionaryAsync(u => u.Id, u => u.FullName, cancellationToken);

        var productRows = lines
            .GroupBy(l => l.ProductId)
            .Select(g =>
            {
                var quantity = g.Sum(x => x.Quantity);
                var cost = g.Sum(x => x.Quantity * x.UnitCost);
                var last = g.OrderByDescending(x => x.CreatedAt).First();
                var info = products.GetValueOrDefault(g.Key);
                return new SupplierProductRow(
                    g.Key,
                    info.Name ?? "منتج محذوف",
                    info.Unit ?? string.Empty,
                    quantity,
                    decimal.Round(cost, 2, MidpointRounding.AwayFromZero),
                    quantity == 0 ? 0m : decimal.Round(cost / quantity, 4, MidpointRounding.AwayFromZero),
                    g.Min(x => x.UnitCost),
                    g.Max(x => x.UnitCost),
                    last.UnitCost,
                    last.CreatedAt,
                    g.Count());
            })
            .OrderByDescending(p => p.TotalCost)
            .ToList();

        var receiptsOut = receiptRows.Select(r =>
        {
            var info = staffNames.GetValueOrDefault(r.CreatedById);
            var receiptLines = pageLines
                .Where(l => l.ReceiptId == r.Id)
                .Select(l =>
                {
                    var product = products.GetValueOrDefault(l.ProductId);
                    return new SupplierReceiptLine(
                        l.ProductId,
                        product.Name ?? "منتج محذوف",
                        product.Unit ?? string.Empty,
                        l.Quantity,
                        l.UnitCost,
                        decimal.Round(l.Quantity * l.UnitCost, 2, MidpointRounding.AwayFromZero));
                })
                .ToList();
            return new SupplierReceiptRow(
                r.Id,
                r.CreatedAt,
                r.InvoiceReference,
                r.Status.ToString(),
                r.TotalCost,
                r.ShiftId,
                string.IsNullOrWhiteSpace(info) ? null : info,
                r.Notes,
                receiptLines);
        }).ToList();

        var displayName = key.Length == 0
            ? UnassignedName
            : SupplierNames.Normalize(latestName) ?? UnassignedName;

        return new SupplierDetail(
            key,
            displayName,
            key.Length == 0,
            totalReceipts,
            lines.Sum(l => l.Quantity),
            summary.Where(r => r.Status != StockReceiptStatus.Rejected).Sum(r => r.TotalCost),
            summary.Where(r => r.Status == StockReceiptStatus.Approved).Sum(r => r.TotalCost),
            summary.Where(r => r.Status == StockReceiptStatus.Pending).Sum(r => r.TotalCost),
            summary.Where(r => r.Status == StockReceiptStatus.Rejected).Sum(r => r.TotalCost),
            summary.Count(r => r.Status == StockReceiptStatus.Pending),
            summary.Count(r => r.Status == StockReceiptStatus.Rejected),
            summary.Count == 0 ? null : summary.Min(r => r.CreatedAt),
            summary.Count == 0 ? null : summary.Max(r => r.CreatedAt),
            productRows,
            receiptsOut,
            pageNo,
            size);
    }

    private sealed record ReceiptLineProjection(Guid ReceiptId, Guid ProductId, decimal Quantity, decimal UnitCost);

    /// <summary>Receipts of one supplier. Names match after trimming, collapsing inner spaces and ignoring case.</summary>
    private IQueryable<StockReceipt> ReceiptsForKey(string key)
    {
        var receipts = _db.StockReceipts.AsNoTracking();
        if (key.Length == 0)
            return receipts.Where(r => r.SupplierName == null || r.SupplierName.Trim() == "");

        return receipts.Where(r => r.SupplierName != null &&
            r.SupplierName.Replace("  ", " ").Replace("  ", " ").Trim().ToLower() == key);
    }

    private static IQueryable<StockReceipt> InRange(IQueryable<StockReceipt> receipts, DateTimeOffset? from, DateTimeOffset? to)
    {
        if (from is { } start)
            receipts = receipts.Where(r => r.CreatedAt >= start);
        if (to is { } end)
            receipts = receipts.Where(r => r.CreatedAt < end);
        return receipts;
    }
}
