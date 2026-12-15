namespace GHOST.Domain.Enums;

/// <summary>How a stock receipt is settled with its supplier.</summary>
public enum StockReceiptPaymentTerms
{
    /// <summary>Cash left the drawer when the goods were received (the behaviour every existing receipt has).</summary>
    PaidInCash = 1,

    /// <summary>On credit: the amount becomes a payable on the supplier's account and cash leaves only when a payment is recorded.</summary>
    OnCredit = 2,

    /// <summary>
    /// An opening balance: goods that were already on the shelf when the venue started using GHOST. Stock and its
    /// real cost go up, and no cash leaves the drawer and no supplier is owed, because the purchase happened before
    /// the system did (owner's rule, 6 Dec 2026: an opening count never invents a debt and never takes money out of
    /// the drawer).
    /// </summary>
    Opening = 3,

    /// <summary>
    /// Paid out of the venue's treasury (the safe), not out of one shift's drawer (owner, 13 Dec 2026: "الادمن يقدر يزود
    /// ويكتب بردو فاتورة سعرها ولو دفع من الخزينة او الدرج"). The money leaves the treasury pool through the same
    /// settlement an expense or a supplier payment uses, so the safe is guarded by what it really holds and the outflow
    /// shows on the owner's treasury page. No cash movement is written by the receipt itself; nothing is owed to a
    /// supplier, because the goods are paid for.
    /// </summary>
    PaidFromTreasury = 4
}
