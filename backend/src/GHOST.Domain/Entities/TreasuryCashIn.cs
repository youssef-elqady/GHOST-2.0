using GHOST.Domain.Common;
using GHOST.Domain.Exceptions;

namespace GHOST.Domain.Entities;

/// <summary>
/// Why cash moved at the treasury level, outside any shift's drawer. The owner's list (11 Dec 2026, 4:38): collecting a
/// debt, and a refund. A fixed list, no free text and no extra detail, because a cash-in without a named purpose is
/// exactly what he does not trust.
/// </summary>
public enum TreasuryCashPurpose
{
    /// <summary>Money the Admin collected on a debt and brought into the venue: it increases the treasury.</summary>
    DebtCollection = 1,

    /// <summary>
    /// Money the venue paid back to a customer when no shift was open to take it out of: it decreases the treasury.
    /// It sits in this table because it is the same kind of movement (cash at the treasury level, no drawer), and its
    /// sign comes from the purpose so the pool is computed one way and cannot disagree with itself.
    /// </summary>
    Refund = 2,

    /// <summary>
    /// Money returned to the treasury when a supplier payment is reversed (owner, 12 Dec 2026: the reversal returns the
    /// amount to the source it was paid from). It increases the treasury, and it exists so a return that cannot go back
    /// into a drawer - the drawer was closed, or the money never came out of a drawer - is still recorded with a name
    /// instead of being posted into whichever drawer happens to be open.
    /// </summary>
    SupplierPaymentReversal = 3,

    /// <summary>
    /// Money returned to the treasury when a stock receipt that was paid from the treasury is rejected (owner, 13 Dec
    /// 2026: a rejected receipt is a reversal like any other, and it returns the money to the source it left). It
    /// increases the treasury. Before this value existed a rejected treasury purchase either went back into whichever
    /// drawer was open or was not returned at all, and the safe stayed short either way.
    /// </summary>
    StockPurchaseReversal = 4
}

/// <summary>
/// Cash that moves at the treasury level, not through a shift's drawer (owner, 11 Dec 2026). Before this, every pound in
/// the system had to belong to a drawer, so money the Admin brought in or paid back on a day with no open shift had
/// nowhere to be recorded. Append-only, like the drawer's own ledger: a mistake is a new movement, never an edit.
/// </summary>
public sealed class TreasuryCashIn : BaseEntity
{
    public const int MaxSourceTypeLength = 50;
    public const int MaxKeyLength = 64;

    public decimal Amount { get; private set; }

    public TreasuryCashPurpose Purpose { get; private set; }

    /// <summary>What the money is attached to, such as the debt it collects. Both parts are set, or neither.</summary>
    public string? SourceType { get; private set; }

    public Guid? SourceId { get; private set; }

    public Guid EnteredById { get; private set; }

    /// <summary>One key per movement, so a double tap or a retried request cannot record the money twice.</summary>
    public string? IdempotencyKey { get; private set; }

    /// <summary>+Amount when the money came in, -Amount when it went back out (a refund paid with no shift open).</summary>
    public decimal SignedAmount => Purpose == TreasuryCashPurpose.Refund ? -Amount : Amount;

    public bool IsOutflow => Purpose == TreasuryCashPurpose.Refund;

    private TreasuryCashIn()
    {
    }

    public static TreasuryCashIn Create(
        decimal amount,
        TreasuryCashPurpose purpose,
        Guid enteredById,
        string? sourceType = null,
        Guid? sourceId = null,
        string? idempotencyKey = null)
    {
        if (amount <= 0)
            throw new BusinessRuleValidationException("The amount must be greater than zero.");
        if (decimal.Round(amount, 2) != amount)
            throw new BusinessRuleValidationException("The amount cannot have more than two decimal places.");
        if (!Enum.IsDefined(purpose))
            throw new BusinessRuleValidationException("Choose the reason the money moved from the list.");
        if (enteredById == Guid.Empty)
            throw new BusinessRuleValidationException("The acting user is required.");

        var type = string.IsNullOrWhiteSpace(sourceType) ? null : sourceType.Trim();
        if (type is { Length: > MaxSourceTypeLength })
            throw new BusinessRuleValidationException($"The source type cannot exceed {MaxSourceTypeLength} characters.");
        if ((type is null) != (sourceId is null))
            throw new BusinessRuleValidationException("The source needs both its type and its id, or neither.");

        var key = string.IsNullOrWhiteSpace(idempotencyKey) ? null : idempotencyKey.Trim();
        if (key is { Length: > MaxKeyLength })
            throw new BusinessRuleValidationException($"The idempotency key cannot exceed {MaxKeyLength} characters.");

        return new TreasuryCashIn
        {
            Amount = amount,
            Purpose = purpose,
            SourceType = type,
            SourceId = sourceId,
            EnteredById = enteredById,
            IdempotencyKey = key
        };
    }
}
