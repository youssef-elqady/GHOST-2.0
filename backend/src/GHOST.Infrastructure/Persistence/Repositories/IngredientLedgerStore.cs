using GHOST.Application.Inventory;
using GHOST.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace GHOST.Infrastructure.Persistence.Repositories;

/// <summary>Reads one ingredient's movement rows. Read-only: nothing here adds, changes or removes a movement.</summary>
public sealed class IngredientLedgerStore : IIngredientLedgerStore
{
    public const int MaxRows = 2000;

    private readonly GHOSTDbContext _db;

    public IngredientLedgerStore(GHOSTDbContext db) => _db = db;

    public async Task<IngredientLedgerSource?> ReadAsync(Guid ingredientId, DateTimeOffset? from, DateTimeOffset? to, CancellationToken cancellationToken = default)
    {
        var ingredient = await _db.Products.AsNoTracking()
            .Where(p => p.Id == ingredientId && p.IsIngredient)
            .Select(p => new { p.Id, p.Name, p.Unit, p.PackName, p.PackSize, p.StockQuantity })
            .FirstOrDefaultAsync(cancellationToken);
        if (ingredient is null) return null;

        var query = _db.StockMovements.AsNoTracking().Where(m => m.ProductId == ingredientId);
        if (from is { } start) query = query.Where(m => m.CreatedAt >= start);
        if (to is { } end) query = query.Where(m => m.CreatedAt < end);

        // The newest rows win when a range is longer than the cap; the page says so.
        var newest = await query.OrderByDescending(m => m.CreatedAt).Take(MaxRows + 1).ToListAsync(cancellationToken);
        var truncated = newest.Count > MaxRows;
        var moves = newest.Take(MaxRows).OrderBy(m => m.CreatedAt).ToList();

        decimal opening = 0m;
        if (moves.Count > 0)
        {
            var first = moves[0].CreatedAt;
            var before = await _db.StockMovements.AsNoTracking()
                .Where(m => m.ProductId == ingredientId && m.CreatedAt < first)
                .OrderByDescending(m => m.CreatedAt)
                .Select(m => (decimal?)m.BalanceAfter)
                .FirstOrDefaultAsync(cancellationToken);
            opening = before ?? 0m;
        }
        else if (from is { } cutoff)
        {
            var before = await _db.StockMovements.AsNoTracking()
                .Where(m => m.ProductId == ingredientId && m.CreatedAt < cutoff)
                .OrderByDescending(m => m.CreatedAt)
                .Select(m => (decimal?)m.BalanceAfter)
                .FirstOrDefaultAsync(cancellationToken);
            opening = before ?? 0m;
        }

        var userIds = moves.Select(m => m.UserId).Distinct().ToList();
        var names = await _db.Users.AsNoTracking()
            .Where(u => userIds.Contains(u.Id))
            .Select(u => new { u.Id, u.FullName, u.UserName })
            .ToListAsync(cancellationToken);
        var nameById = names.ToDictionary(u => u.Id, u => string.IsNullOrWhiteSpace(u.FullName) ? u.UserName : u.FullName);

        var saleIds = moves.Where(m => m.SourceType == nameof(Sale) && m.SourceId != null).Select(m => m.SourceId!.Value).Distinct().ToList();
        var invoices = saleIds.Count == 0
            ? new Dictionary<Guid, string>()
            : await _db.Sales.AsNoTracking().Where(s => saleIds.Contains(s.Id)).Select(s => new { s.Id, s.InvoiceNumber }).ToDictionaryAsync(s => s.Id, s => s.InvoiceNumber, cancellationToken);

        var receiptIds = moves.Where(m => m.SourceType == nameof(StockReceipt) && m.SourceId != null).Select(m => m.SourceId!.Value).Distinct().ToList();
        var receipts = receiptIds.Count == 0
            ? new Dictionary<Guid, (string? Invoice, string? Supplier)>()
            : (await _db.StockReceipts.AsNoTracking().Where(r => receiptIds.Contains(r.Id)).Select(r => new { r.Id, r.InvoiceReference, r.SupplierName }).ToListAsync(cancellationToken))
                .ToDictionary(r => r.Id, r => (Invoice: r.InvoiceReference, Supplier: r.SupplierName));

        var rows = moves.Select(m => new IngredientLedgerSourceRow(
            m.Id, m.Type, m.QtyDelta, m.BalanceAfter, m.UserId,
            nameById.GetValueOrDefault(m.UserId), m.Reason, m.SourceType, m.SourceId,
            m.SourceType == nameof(Sale) && m.SourceId is { } sid ? invoices.GetValueOrDefault(sid) : null,
            m.SourceType == nameof(StockReceipt) && m.SourceId is { } rid && receipts.TryGetValue(rid, out var rc) ? rc.Invoice : null,
            m.SourceType == nameof(StockReceipt) && m.SourceId is { } rid2 && receipts.TryGetValue(rid2, out var rc2) ? rc2.Supplier : null,
            m.CreatedAt)).ToList();

        return new IngredientLedgerSource(
            ingredient.Id, ingredient.Name, ingredient.Unit, ingredient.PackName, ingredient.PackSize,
            ingredient.StockQuantity, opening, rows, truncated);
    }
}
