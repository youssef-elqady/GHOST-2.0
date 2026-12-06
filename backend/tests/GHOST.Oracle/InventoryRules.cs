namespace GHOST.Oracle;

public enum StockBand
{
    Untracked = 0,
    Critical = 1,
    Low = 2,
    Good = 3
}

/// <summary>
/// Stock rules (SRS 4.4, owner's decisions): a purchase raises stock and moves the weighted average cost to
/// (old value + bought value) / new quantity, kept to four decimals; reversing a purchase takes its goods and their
/// value out together; stock never goes below zero on a sale; the level bands are "below the minimum is critical,
/// up to the warning figure is low".
/// </summary>
public static class InventoryRules
{
    public static decimal AverageCostAfterPurchase(decimal oldQuantity, decimal oldAverageCost, decimal boughtQuantity, decimal unitCost)
    {
        if (boughtQuantity <= 0m)
            throw new ArgumentOutOfRangeException(nameof(boughtQuantity), "Bought quantity must be above zero.");
        if (unitCost < 0m)
            throw new ArgumentOutOfRangeException(nameof(unitCost), "Unit cost cannot be negative.");

        var newQuantity = oldQuantity + boughtQuantity;
        var value = oldQuantity * oldAverageCost + boughtQuantity * unitCost;
        return Money.RoundCost(value / newQuantity);
    }

    /// <summary>
    /// Average after a purchase reversal: the goods and their cost leave together. When the remaining value is not
    /// positive (part of the goods were already sold) the average is left alone rather than corrupted.
    /// </summary>
    public static decimal AverageCostAfterReversal(decimal oldQuantity, decimal oldAverageCost, decimal removedQuantity, decimal unitCost)
    {
        var newQuantity = oldQuantity - removedQuantity;
        if (newQuantity <= 0m)
            return oldAverageCost;
        var remainingValue = oldQuantity * oldAverageCost - removedQuantity * unitCost;
        return remainingValue > 0m ? Money.RoundCost(remainingValue / newQuantity) : oldAverageCost;
    }

    public static StockBand Band(decimal quantity, decimal minStock, decimal warningStock, bool trackStock)
        => !trackStock ? StockBand.Untracked
            : quantity < minStock ? StockBand.Critical
            : quantity <= warningStock ? StockBand.Low
            : StockBand.Good;

    public static bool CanSell(decimal stockQuantity, decimal requestedQuantity) => stockQuantity >= requestedQuantity;

    public static decimal StockAfterSale(decimal stockQuantity, decimal quantity) => stockQuantity - quantity;
}
