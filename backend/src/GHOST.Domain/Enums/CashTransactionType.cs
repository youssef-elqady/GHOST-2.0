namespace GHOST.Domain.Enums;

public enum CashTransactionType
{
    OpeningBalance = 1,
    SaleCash = 2,
    Expense = 3,
    Withdrawal = 4,
    StockPurchase = 5,
    StockPurchaseReversal = 6,
    HandoverOut = 7,
    HandoverIn = 8,
    Refund = 9,
    Adjustment = 10,

    /// <summary>Cash paid to a supplier against an on-credit receipt.</summary>
    SupplierPayment = 11,

    /// <summary>An Admin received money from a customer who owed the venue for an unpaid part of an invoice.</summary>
    DebtPayment = 12,

    /// <summary>The owner took cash out of the venue's treasury. Out only, reason required.</summary>
    OwnerCollection = 13,

    /// <summary>The venue paid the admin back for an expense he paid from his own pocket (design 3, 11 Dec 2026).</summary>
    AdminPayableRepayment = 14
}
