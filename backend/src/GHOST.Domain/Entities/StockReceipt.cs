using GHOST.Domain.Common;
using GHOST.Domain.Enums;
using GHOST.Domain.Exceptions;

namespace GHOST.Domain.Entities;

public sealed class StockReceiptItem
{
    public Guid Id { get; private set; }
    public Guid ReceiptId { get; private set; }
    public Guid ProductId { get; private set; }
    public decimal Quantity { get; private set; }
    public decimal UnitCost { get; private set; }
    public DateOnly? ExpiryDate { get; private set; }

    private StockReceiptItem()
    {
    }

    internal StockReceiptItem(Guid receiptId, Guid productId, decimal quantity, decimal unitCost, DateOnly? expiry)
    {
        Id = Guid.NewGuid();
        ReceiptId = receiptId;
        ProductId = productId;
        Quantity = quantity;
        UnitCost = unitCost;
        ExpiryDate = expiry;
    }

    public decimal LineTotal => decimal.Round(Quantity * UnitCost, 2, MidpointRounding.AwayFromZero);
}

/// <summary>
/// Goods received by Staff (SRS FR-34/35). Stock goes up immediately and cash leaves the drawer
/// in the same step; the receipt stays Pending until an Admin approves or rejects it.
/// </summary>
public sealed class StockReceipt : BaseEntity
{
    private readonly List<StockReceiptItem> _items = new();

    public Guid ShiftId { get; private set; }
    public Guid CreatedById { get; private set; }
    public string? SupplierName { get; private set; }

    public const int MaxReferenceLength = 100;
    public const int MaxNotesLength = 500;

    /// <summary>Purchase invoice number or other reference, optional.</summary>
    public string? InvoiceReference { get; private set; }

    public string? Notes { get; private set; }

    public const int MaxIdempotencyKeyLength = 100;

    /// <summary>Client-generated key. The same key from the same user can create the receipt only once.</summary>
    public string? IdempotencyKey { get; private set; }

    /// <summary>SHA-256 of the request content, used to tell a true retry from a different request with the same key.</summary>
    public string? RequestFingerprint { get; private set; }

    public StockReceiptStatus Status { get; private set; }

    /// <summary>Cash at delivery (default) or on credit, which leaves the amount as a payable on the supplier's account.</summary>
    public StockReceiptPaymentTerms PaymentTerms { get; private set; } = StockReceiptPaymentTerms.PaidInCash;
    public decimal TotalCost { get; private set; }
    public Guid? DecidedById { get; private set; }
    public DateTimeOffset? DecidedAt { get; private set; }
    public string? RejectionReason { get; private set; }
    public ReceiptRejectionOutcome? RejectionOutcome { get; private set; }

    public IReadOnlyCollection<StockReceiptItem> Items => _items.AsReadOnly();

    /// <summary>
    /// Cash left the venue when these goods arrived, so a rejection that gives the money back has something to give back:
    /// from the shift's drawer (<see cref="StockReceiptPaymentTerms.PaidInCash"/>) or from the treasury
    /// (<see cref="StockReceiptPaymentTerms.PaidFromTreasury"/>). A credit receipt and an opening count moved no cash.
    /// </summary>
    public bool PaidFromCash => PaymentTerms is StockReceiptPaymentTerms.PaidInCash or StockReceiptPaymentTerms.PaidFromTreasury;

    private StockReceipt()
    {
    }

    public sealed record Line(Product Product, decimal Quantity, decimal UnitCost, DateOnly? ExpiryDate);

    /// <summary>
    /// Records the receipt, raises stock for every line and takes the total out of the shift's drawer.
    /// Pure domain logic; the caller persists the shift, products and receipt in one unit of work.
    /// </summary>
    public static StockReceipt Receive(Shift shift, Guid staffId, string? supplierName, IReadOnlyList<Line> lines,
        string? invoiceReference = null, string? notes = null,
        string? idempotencyKey = null, string? requestFingerprint = null,
        StockReceiptPaymentTerms paymentTerms = StockReceiptPaymentTerms.PaidInCash)
    {
        var key = string.IsNullOrWhiteSpace(idempotencyKey) ? null : idempotencyKey.Trim();
        if (key is { Length: > MaxIdempotencyKeyLength })
            throw new BusinessRuleValidationException($"Idempotency key cannot exceed {MaxIdempotencyKeyLength} characters.");

        var reference = string.IsNullOrWhiteSpace(invoiceReference) ? null : invoiceReference.Trim();
        var note = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim();
        if (reference is { Length: > MaxReferenceLength })
            throw new BusinessRuleValidationException($"Invoice reference cannot exceed {MaxReferenceLength} characters.");
        if (note is { Length: > MaxNotesLength })
            throw new BusinessRuleValidationException($"Notes cannot exceed {MaxNotesLength} characters.");

        if (lines.Count == 0)
            throw new BusinessRuleValidationException("A receipt needs at least one item.");

        if (lines.Select(l => l.Product.Id).Distinct().Count() != lines.Count)
            throw new BusinessRuleValidationException("Each product can appear only once per receipt.");

        var receipt = new StockReceipt
        {
            ShiftId = shift.Id,
            CreatedById = staffId,
            SupplierName = string.IsNullOrWhiteSpace(supplierName) ? null : supplierName.Trim(),
            InvoiceReference = reference,
            Notes = note,
            IdempotencyKey = key,
            RequestFingerprint = key is null ? null : requestFingerprint,
            Status = StockReceiptStatus.Approved,
            PaymentTerms = paymentTerms
        };

        foreach (var line in lines)
        {
            if (line.Quantity <= 0)
                throw new BusinessRuleValidationException("Quantity must be greater than zero.");
            if (line.UnitCost < 0)
                throw new BusinessRuleValidationException("Unit cost cannot be negative.");
            if (paymentTerms == StockReceiptPaymentTerms.Opening && line.UnitCost <= 0)
                throw new BusinessRuleValidationException("An opening balance needs a real cost per unit: that cost is what makes the stock value true.");

            receipt._items.Add(new StockReceiptItem(
                receipt.Id, line.Product.Id, line.Quantity, line.UnitCost, line.ExpiryDate));
        }

        receipt.TotalCost = receipt._items.Sum(i => i.LineTotal);

        // Every refusal first: each product must accept the purchase and the drawer must cover a cash purchase, BEFORE cash leaves
        // or stock moves (owner, 6 Dec 2026). Otherwise a refusal on the second step leaves the first step done.
        foreach (var line in lines)
            line.Product.EnsureCanApplyMovement(StockMovementType.Purchase, line.Quantity, line.UnitCost);
        if (receipt.TotalCost > 0 && paymentTerms == StockReceiptPaymentTerms.PaidInCash)
            shift.EnsureCashCanBeRecorded(CashTransactionType.StockPurchase, CashDirection.Out, receipt.TotalCost, staffId, "Stock receipt", "StockPurchase");

        // Cash leaves the drawer only for a cash purchase. An opening balance and a credit purchase move no money.
        if (receipt.TotalCost > 0 && paymentTerms == StockReceiptPaymentTerms.PaidInCash)
        {
            // Throws when the drawer cannot cover it or the shift is closed (BD-14).
            shift.RecordCash(
                CashTransactionType.StockPurchase,
                CashDirection.Out,
                receipt.TotalCost,
                staffId,
                reason: "Stock receipt",
                category: "StockPurchase",
                sourceType: nameof(StockReceipt),
                sourceId: receipt.Id,
                idempotencyKey: $"receipt:{receipt.Id}");
        }

        foreach (var line in lines)
        {
            line.Product.ApplyMovement(
                StockMovementType.Purchase,
                line.Quantity,
                staffId,
                paymentTerms == StockReceiptPaymentTerms.Opening ? "Opening balance" : "Stock receipt",
                shiftId: shift.Id,
                unitCost: line.UnitCost,
                sourceType: nameof(StockReceipt),
                sourceId: receipt.Id);
        }

        return receipt;
    }

    public void Approve(Guid adminId)
    {
        EnsurePending();
        Status = StockReceiptStatus.Approved;
        DecidedById = adminId;
        DecidedAt = GhostClock.UtcNow;
        MarkAsUpdated();
    }

    /// <summary>
    /// Rejects the receipt: stock is reversed per line and, for <see cref="ReceiptRejectionOutcome.ReverseCash"/>,
    /// the money returns to the given open shift. Fails as a whole if any product has already been sold.
    /// </summary>
    /// <param name="netLivePaymentsOnReceipt">
    /// What the supplier payments still live on this receipt come to: the payments linked to it minus their reversal rows,
    /// read by the caller inside the same locked transaction that decides the rejection. A rejection removes the purchase
    /// side of a credit receipt but leaves its payments counted, so a live payment here would drop the supplier's balance
    /// below zero (QA-AX03). Owner, 20 Dec 2026: the receipt is not rejected until that net is zero, for every payment
    /// term; the original payment is never changed, only a reversal row added through the existing reversal path.
    /// </param>
    public void Reject(
        Guid adminId,
        string reason,
        ReceiptRejectionOutcome outcome,
        IReadOnlyDictionary<Guid, Product> products,
        Shift? cashReturnShift,
        decimal netLivePaymentsOnReceipt)
    {
        EnsureReversible();

        if (string.IsNullOrWhiteSpace(reason))
            throw new BusinessRuleValidationException("A rejection reason is required.");

        if (!Enum.IsDefined(outcome))
            throw new BusinessRuleValidationException("Rejection outcome is invalid.");

        // Owner, 20 Dec 2026: no rejection while a live payment is still linked to this receipt. Refused before anything
        // is touched - no status change, no stock back, no cash movement, no payment row - so a refusal writes nothing.
        var livePayment = decimal.Round(netLivePaymentsOnReceipt, 2, MidpointRounding.AwayFromZero);
        if (livePayment != 0m)
            throw new BusinessRuleValidationException(
                $"This receipt carries a live supplier payment of {livePayment:N2}. Reverse the payment before rejecting the receipt.");

        // Every refusal first (owner, 6 Dec 2026): no stock moves unless every product can be reversed and the cash can return.
        // Only a drawer-paid receipt puts cash back into a drawer. A treasury-paid one is returned to the treasury by the
        // handler (owner, 13 Dec 2026), because paying it back into a cashier's drawer would leave the safe short.
        var reverseCash = outcome == ReceiptRejectionOutcome.ReverseCash && TotalCost > 0
                          && PaymentTerms == StockReceiptPaymentTerms.PaidInCash;
        if (reverseCash)
        {
            if (cashReturnShift is null)
                throw new BusinessRuleValidationException(
                    "Reversing the cash needs an open shift to receive it.");
            cashReturnShift.EnsureCashCanBeRecorded(CashTransactionType.StockPurchaseReversal, CashDirection.In, TotalCost, adminId, $"Receipt rejected: {reason.Trim()}", "StockPurchaseReversal");
        }
        foreach (var item in _items)
        {
            if (!products.TryGetValue(item.ProductId, out var checkedProduct))
                throw new BusinessRuleValidationException("A receipt product was not found.");
            checkedProduct.EnsureCanApplyMovement(StockMovementType.PurchaseReversal, item.Quantity, item.UnitCost);
        }

        foreach (var item in _items)
        {
            if (!products.TryGetValue(item.ProductId, out var product))
                throw new BusinessRuleValidationException("A receipt product was not found.");

            product.ApplyMovement(
                StockMovementType.PurchaseReversal,
                item.Quantity,
                adminId,
                $"Receipt rejected: {reason.Trim()}",
                shiftId: cashReturnShift?.Id,
                unitCost: item.UnitCost,
                sourceType: nameof(StockReceipt),
                sourceId: Id);
        }

        // Only a receipt that really paid moved money: the drawer's or the treasury's. One on credit and an opening count
        // have nothing to give back to a drawer.
        if (outcome == ReceiptRejectionOutcome.ReverseCash && TotalCost > 0
            && PaymentTerms == StockReceiptPaymentTerms.PaidInCash)
        {
            if (cashReturnShift is null)
                throw new BusinessRuleValidationException(
                    "Reversing the cash needs an open shift to receive it.");

            cashReturnShift.RecordCash(
                CashTransactionType.StockPurchaseReversal,
                CashDirection.In,
                TotalCost,
                adminId,
                reason: $"Receipt rejected: {reason.Trim()}",
                category: "StockPurchaseReversal",
                sourceType: nameof(StockReceipt),
                sourceId: Id,
                idempotencyKey: $"receipt-reversal:{Id}");
        }

        Status = StockReceiptStatus.Rejected;
        RejectionReason = reason.Trim();
        RejectionOutcome = outcome;
        DecidedById = adminId;
        DecidedAt = GhostClock.UtcNow;
        MarkAsUpdated();
    }

    /// <summary>A receipt is recorded as approved when it happens (owner's rule, 3 Dec 2026), so the admin's undo
    /// works on an approved receipt; older pending rows stay reversible too.</summary>
    private void EnsureReversible()
    {
        if (Status is not (StockReceiptStatus.Pending or StockReceiptStatus.Approved))
            throw new BusinessRuleValidationException("Only a pending or approved receipt can be reversed.");
    }

    private void EnsurePending()
    {
        if (Status != StockReceiptStatus.Pending)
            throw new BusinessRuleValidationException("This receipt has already been decided.");
    }
}
