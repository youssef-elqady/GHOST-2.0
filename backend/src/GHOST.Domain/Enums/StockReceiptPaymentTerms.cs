namespace GHOST.Domain.Enums;

/// <summary>How a stock receipt is settled with its supplier.</summary>
public enum StockReceiptPaymentTerms
{
    /// <summary>Cash left the drawer when the goods were received (the behaviour every existing receipt has).</summary>
    PaidInCash = 1,

    /// <summary>On credit: the amount becomes a payable on the supplier's account and cash leaves only when a payment is recorded.</summary>
    OnCredit = 2,

    /// <summary>Recorded by staff: no cash leaves the drawer and nothing is owed to a supplier. The Admin settles the cost outside the drawer.</summary>
    NotFromDrawer = 3
}
