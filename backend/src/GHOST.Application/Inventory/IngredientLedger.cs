using GHOST.Domain.Enums;

namespace GHOST.Application.Inventory;

/// <summary>One stock movement of an ingredient as the store read it, with the names the screen needs.</summary>
public sealed record IngredientLedgerSourceRow(
    Guid Id,
    StockMovementType Type,
    decimal QtyDelta,
    decimal BalanceAfter,
    Guid UserId,
    string? UserName,
    string Reason,
    string? SourceType,
    Guid? SourceId,
    string? SaleInvoiceNumber,
    string? ReceiptInvoiceReference,
    string? ReceiptSupplier,
    DateTimeOffset CreatedAt);

/// <summary>What the store hands the handler: the ingredient, the balance before the range and the movements in it, oldest first.</summary>
public sealed record IngredientLedgerSource(
    Guid IngredientId,
    string Name,
    string Unit,
    string? PackName,
    decimal? PackSize,
    decimal CurrentStock,
    decimal OpeningBalance,
    IReadOnlyList<IngredientLedgerSourceRow> Rows,
    bool Truncated);

/// <summary>Read-only access to the append-only movement rows of one ingredient. Nothing here writes.</summary>
public interface IIngredientLedgerStore
{
    /// <summary>Null when the id is not an ingredient. Rows are those with <c>from &lt;= CreatedAt &lt; to</c>.</summary>
    Task<IngredientLedgerSource?> ReadAsync(Guid ingredientId, DateTimeOffset? from, DateTimeOffset? to, CancellationToken cancellationToken = default);
}

/// <summary>Delivery, sale deduction, staff use or adjustment: the four groups the owner reads the ledger by.</summary>
public enum IngredientLedgerKind
{
    Delivery = 1,
    SaleDeduction = 2,
    StaffUse = 3,
    Adjustment = 4
}

public sealed record IngredientLedgerRowDto(
    Guid Id,
    DateTimeOffset At,
    string Kind,
    string MovementType,
    decimal Quantity,
    decimal? QuantityInPacks,
    string ReferenceKind,
    string Reference,
    Guid UserId,
    string? UserName,
    decimal BalanceAfter,
    decimal? BalanceAfterInPacks);

public sealed record IngredientLedgerDto(
    Guid IngredientId,
    string Name,
    string Unit,
    string? PackName,
    decimal? PackSize,
    decimal CurrentStock,
    decimal OpeningBalance,
    decimal ClosingBalance,
    decimal TotalIn,
    decimal TotalOut,
    bool Truncated,
    IReadOnlyList<IngredientLedgerRowDto> Rows);

/// <summary>
/// The movement ledger of one ingredient: every row of the append-only history in the range, newest first, each with the
/// balance the server stored when it happened. The balance is read, never recomputed, so the page cannot disagree with the stock.
/// </summary>
public sealed class IngredientLedgerHandler
{
    private readonly IIngredientLedgerStore _store;

    public IngredientLedgerHandler(IIngredientLedgerStore store) => _store = store;

    public async Task<IngredientLedgerDto?> GetAsync(Guid ingredientId, DateTimeOffset? from, DateTimeOffset? to, CancellationToken cancellationToken = default)
    {
        var source = await _store.ReadAsync(ingredientId, from, to, cancellationToken);
        if (source is null) return null;

        decimal? InPacks(decimal value) => source.PackSize is > 0m ? Math.Round(value / source.PackSize.Value, 3) : null;

        var rows = source.Rows
            .OrderByDescending(r => r.CreatedAt)
            .Select(r =>
            {
                var (referenceKind, reference) = ReferenceOf(r);
                return new IngredientLedgerRowDto(
                    r.Id, r.CreatedAt, KindOf(r).ToString(), r.Type.ToString(), r.QtyDelta, InPacks(r.QtyDelta),
                    referenceKind, reference, r.UserId, r.UserName, r.BalanceAfter, InPacks(r.BalanceAfter));
            })
            .ToList();

        var closing = source.Rows.Count == 0
            ? source.OpeningBalance
            : source.Rows.OrderBy(r => r.CreatedAt).Last().BalanceAfter;

        return new IngredientLedgerDto(
            source.IngredientId, source.Name, source.Unit, source.PackName, source.PackSize, source.CurrentStock,
            source.OpeningBalance, closing,
            source.Rows.Where(r => r.QtyDelta > 0).Sum(r => r.QtyDelta),
            -source.Rows.Where(r => r.QtyDelta < 0).Sum(r => r.QtyDelta),
            source.Truncated, rows);
    }

    /// <summary>A staff drink and a sale both arrive as a recipe consumption: the source tells them apart.</summary>
    public static IngredientLedgerKind KindOf(IngredientLedgerSourceRow row) => row.Type switch
    {
        StockMovementType.Purchase or StockMovementType.PurchaseReversal or StockMovementType.IntakeCorrection => IngredientLedgerKind.Delivery,
        StockMovementType.StaffConsumption or StockMovementType.StaffConsumptionReversal => IngredientLedgerKind.StaffUse,
        StockMovementType.Sale or StockMovementType.SaleReturn => IngredientLedgerKind.SaleDeduction,
        StockMovementType.RecipeConsumption => row.SourceType == "StaffConsumption" ? IngredientLedgerKind.StaffUse : IngredientLedgerKind.SaleDeduction,
        _ => IngredientLedgerKind.Adjustment
    };

    /// <summary>The invoice or sale number when there is one, else the reason that was written with the movement.</summary>
    public static (string Kind, string Text) ReferenceOf(IngredientLedgerSourceRow row)
    {
        if (!string.IsNullOrWhiteSpace(row.SaleInvoiceNumber)) return ("Sale", row.SaleInvoiceNumber!);
        if (row.SourceType == "StockReceipt")
        {
            if (!string.IsNullOrWhiteSpace(row.ReceiptInvoiceReference)) return ("Invoice", row.ReceiptInvoiceReference!);
            if (!string.IsNullOrWhiteSpace(row.ReceiptSupplier)) return ("Supplier", row.ReceiptSupplier!);
        }
        return ("Reason", row.Reason);
    }
}
