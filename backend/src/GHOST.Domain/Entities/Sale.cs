using GHOST.Domain.Common;
using GHOST.Domain.Enums;
using GHOST.Domain.Exceptions;

namespace GHOST.Domain.Entities;

public sealed class SaleItem
{
    public Guid Id { get; private set; }
    public Guid SaleId { get; private set; }
    public SaleItemType ItemType { get; private set; }
    public Guid? ProductId { get; private set; }
    public Guid? SessionId { get; private set; }
    public string DescriptionSnapshot { get; private set; } = string.Empty;
    public decimal Quantity { get; private set; }
    public decimal UnitPrice { get; private set; }

    /// <summary>The normal price at sale time when a special price was charged instead. Null on normal-price lines.</summary>
    public decimal? NormalUnitPrice { get; private set; }

    /// <summary>Average cost frozen at the time of sale (FR-53).</summary>
    public decimal UnitCostSnapshot { get; private set; }
    public decimal LineTotal { get; private set; }

    private SaleItem()
    {
    }

    internal static SaleItem ForProduct(Guid saleId, Product product, decimal quantity, decimal? specialUnitPrice = null, decimal? recipeUnitCost = null)
    {
        // The admin's special price is a discount on the shelf price, and the special-price screen refuses one above it.
        // A later price cut can leave it above the shelf price, and then it must not be charged: the special customer
        // would pay more than everyone else, and the sale would record a negative "special price given".
        var unitPrice = specialUnitPrice is { } special && special < product.SalePrice ? special : product.SalePrice;
        return new()
        {
            Id = Guid.NewGuid(),
            SaleId = saleId,
            ItemType = SaleItemType.Product,
            ProductId = product.Id,
            DescriptionSnapshot = product.Name,
            Quantity = quantity,
            UnitPrice = unitPrice,
            NormalUnitPrice = unitPrice < product.SalePrice ? product.SalePrice : null,
            UnitCostSnapshot = recipeUnitCost ?? product.AvgCost,
            LineTotal = decimal.Round(quantity * unitPrice, 2, MidpointRounding.AwayFromZero)
        };
    }

    internal static SaleItem ForGaming(Guid saleId, Guid sessionId, string description, decimal amount)
        => new()
        {
            Id = Guid.NewGuid(),
            SaleId = saleId,
            ItemType = SaleItemType.Gaming,
            SessionId = sessionId,
            DescriptionSnapshot = description,
            Quantity = 1,
            UnitPrice = amount,
            UnitCostSnapshot = 0m,
            LineTotal = amount
        };
}

public sealed class Payment
{
    public Guid Id { get; private set; }
    public Guid SaleId { get; private set; }
    public Guid ShiftId { get; private set; }
    public PaymentMethod Method { get; private set; }
    public decimal Amount { get; private set; }
    public Guid ReceivedById { get; private set; }
    public DateTimeOffset PaidAt { get; private set; }

    private Payment()
    {
    }

    internal Payment(Guid saleId, Guid shiftId, PaymentMethod method, decimal amount, Guid receivedById)
    {
        Id = Guid.NewGuid();
        SaleId = saleId;
        ShiftId = shiftId;
        Method = method;
        Amount = amount;
        ReceivedById = receivedById;
        PaidAt = GhostClock.UtcNow;
    }
}

public sealed class Refund
{
    public Guid Id { get; private set; }
    public Guid SaleId { get; private set; }

    /// <summary>The open drawer the money went out of. Null when no shift was open and it came out of the treasury.</summary>
    public Guid? ShiftId { get; private set; }

    /// <summary>The treasury cash-in that paid it back when no shift was open (owner, 11 Dec 2026).</summary>
    public Guid? CashInId { get; private set; }
    public decimal Amount { get; private set; }
    public string Reason { get; private set; } = string.Empty;
    public Guid ApprovedById { get; private set; }
    public bool ReturnedToStock { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }

    private Refund()
    {
    }

    internal Refund(Guid saleId, Guid? shiftId, Guid? cashInId, decimal amount, string reason, Guid approvedById, bool returnedToStock)
    {
        if (shiftId is not null && cashInId is not null)
            throw new BusinessRuleValidationException("A refund leaves through a shift or through the treasury, never both.");
        Id = Guid.NewGuid();
        SaleId = saleId;
        ShiftId = shiftId;
        CashInId = cashInId;
        Amount = amount;
        Reason = reason;
        ApprovedById = approvedById;
        ReturnedToStock = returnedToStock;
        CreatedAt = GhostClock.UtcNow;
    }
}

/// <summary>
/// One invoice combining a gaming session and/or products (SRS 4.5). Created and paid in cash in a
/// single step (FR-54, FR-57): stock, drawer cash and the invoice change together or not at all.
/// Paid invoices are never deleted; a full refund is the only way back (FR-55).
/// </summary>
public sealed class Sale : BaseEntity
{
    public const int MaxReasonLength = 500;

    private readonly List<SaleItem> _items = new();
    private readonly List<Payment> _payments = new();
    private readonly List<Refund> _refunds = new();

    public string InvoiceNumber { get; private set; } = string.Empty;
    public Guid ShiftId { get; private set; }
    public Guid CreatedById { get; private set; }
    public Guid? SessionId { get; private set; }
    public SaleStatus Status { get; private set; }
    public decimal Subtotal { get; private set; }
    public DiscountType DiscountType { get; private set; }
    public decimal DiscountValue { get; private set; }
    public decimal DiscountAmount { get; private set; }
    public string? DiscountReason { get; private set; }
    public Guid? DiscountApprovedById { get; private set; }
    public decimal Total { get; private set; }
    public decimal PaidTotal { get; private set; }

    public const int MaxCustomerNameLength = 100;

    /// <summary>The customer who owes the unpaid remainder of this invoice, when it was only partly paid.</summary>
    public string? DebtCustomerName { get; private set; }

    /// <summary>What was left unpaid at the till (Total minus the cash received). Zero for a fully paid invoice.</summary>
    public decimal DebtAmount { get; private set; }

    /// <summary>What has been paid against the debt so far. A concurrency token: two payments racing for the same remainder cannot both succeed.</summary>
    public decimal DebtPaid { get; private set; }

    public decimal DebtRemaining => DebtAmount - DebtPaid;

    /// <summary>The customer this invoice belongs to (debt owner or special-price beneficiary). Null on old invoices and plain cash sales.</summary>
    public Guid? CustomerId { get; private set; }

    /// <summary>True when the cashier ticked the special price. Needs a beneficiary (CustomerId).</summary>
    public bool IsSpecialPrice { get; private set; }

    /// <summary>Normal price total minus the special price total, frozen at sale time. Zero when not special.</summary>
    public decimal SpecialPriceDifference { get; private set; }

    public void LinkCustomer(Guid customerId)
    {
        if (customerId == Guid.Empty)
            throw new BusinessRuleValidationException("The customer is required.");
        CustomerId = customerId;
    }

    public void MarkSpecialPrice(Guid beneficiaryCustomerId, decimal difference)
    {
        if (beneficiaryCustomerId == Guid.Empty)
            throw new BusinessRuleValidationException("A special price needs the beneficiary's name.");
        if (difference < 0)
            throw new BusinessRuleValidationException("The special price difference cannot be negative.");
        CustomerId = beneficiaryCustomerId;
        IsSpecialPrice = true;
        SpecialPriceDifference = difference;
    }

    public void ApplyDebtPayment(decimal amount)
    {
        if (amount <= 0)
            throw new BusinessRuleValidationException("A debt payment must be greater than zero.");
        if (Status == SaleStatus.Refunded)
            throw new BusinessRuleValidationException("This invoice was refunded, so its debt is cancelled.");
        if (DebtAmount <= 0)
            throw new BusinessRuleValidationException("Debt was not found.");
        if (DebtRemaining <= 0)
            throw new BusinessRuleValidationException("This debt is already settled.");
        if (amount > DebtRemaining)
            throw new BusinessRuleValidationException($"The payment is more than the remaining debt ({DebtRemaining:N2}).");
        DebtPaid += amount;
    }
    public int PrintCount { get; private set; }
    public string? IdempotencyKey { get; private set; }

    /// <summary>
    /// SHA-256 of what this checkout asked for (lines, session, discount). A retry with the same key must match it,
    /// so a key can never be reused for a different purchase. Two separate purchases use two different keys.
    /// </summary>
    public string? RequestFingerprint { get; private set; }

    public void SetRequestFingerprint(string fingerprint) => RequestFingerprint = fingerprint;
    public DateTimeOffset? PaidAt { get; private set; }

    public IReadOnlyCollection<SaleItem> Items => _items.AsReadOnly();
    public IReadOnlyCollection<Payment> Payments => _payments.AsReadOnly();
    public IReadOnlyCollection<Refund> Refunds => _refunds.AsReadOnly();

    private Sale()
    {
    }

    /// <param name="RecipeUnitCost">Cost of one serving built from the recipe ingredients at their average cost now. Null for a product with no recipe, which keeps its own average cost.</param>
    /// <param name="IsMade">True when the product is prepared from a recipe (a cappuccino, a mixed cup). A made item never has a stock row of its own: the ingredients are what leave the shelf, so the sale does not move the product's own quantity and a refund never puts the product itself back.</param>
    public sealed record ProductLine(Product Product, decimal Quantity, decimal? RecipeUnitCost = null, bool IsMade = false);

    /// <summary>
/// A discount request plus the policy it must respect. The defaults are strict on purpose: an invoice with a zero total
/// is refused unless the caller passes AllowZeroTotal = true (Admin setting), and the cap defaults to the full subtotal.
/// </summary>
public sealed record DiscountInput(
    DiscountType Type, decimal Value, string? Reason, Guid ApprovedById,
    decimal MaxProductPercent = 100m, decimal MaxGamingPercent = 100m, bool AllowZeroTotal = false);

    /// <summary>Total a completed gaming session adds to an invoice.</summary>
    public sealed record GamingLine(Session Session, string Description);

    public static Sale CheckoutCash(
        Shift shift,
        Guid staffId,
        string invoiceNumber,
        IReadOnlyList<ProductLine> products,
        GamingLine? gaming,
        DiscountInput? discount,
        string? idempotencyKey,
        decimal? amountReceived = null,
        string? debtCustomerName = null,
        Guid? customerId = null,
        bool specialPrice = false,
        bool allowDebt = false)
    {
        if (specialPrice && customerId is null)
            throw new BusinessRuleValidationException("A special price needs the beneficiary's name.");
        if (string.IsNullOrWhiteSpace(invoiceNumber))
            throw new BusinessRuleValidationException("Invoice number is required.");

        if (products.Count == 0 && gaming is null)
            throw new BusinessRuleValidationException("An invoice needs at least one item.");

        if (products.Select(p => p.Product.Id).Distinct().Count() != products.Count)
            throw new BusinessRuleValidationException("Each product can appear only once per invoice.");

        var sale = new Sale
        {
            InvoiceNumber = invoiceNumber,
            ShiftId = shift.Id,
            CreatedById = staffId,
            IdempotencyKey = string.IsNullOrWhiteSpace(idempotencyKey) ? null : idempotencyKey.Trim(),
            Status = SaleStatus.Draft
        };

        if (gaming is not null)
        {
            var session = gaming.Session;
            if (session.Status != SessionStatus.Completed)
                throw new BusinessRuleValidationException("Only a completed session can be invoiced.");

            var amount = session.GetTotalAmount();
            sale.SessionId = session.Id;
            sale._items.Add(SaleItem.ForGaming(sale.Id, session.Id, gaming.Description, amount));
        }

        foreach (var line in products)
        {
            if (line.Quantity <= 0 || decimal.Round(line.Quantity, 3) != line.Quantity)
                throw new BusinessRuleValidationException("Quantity must be greater than zero.");

            if (!line.Product.IsSellable)
                throw new BusinessRuleValidationException(
                    $"'{line.Product.Name}' cannot be sold (waiting for an Admin price, or disabled).");

            // Freeze price and cost before the stock movement can change the average cost.
            // Special price: only products the admin put on the list. Everything else keeps its normal price.
            var special = specialPrice ? line.Product.SpecialPrice : null;
            sale._items.Add(SaleItem.ForProduct(sale.Id, line.Product, line.Quantity, special, line.RecipeUnitCost));
        }

        if (customerId is { } owner)
        {
            var difference = sale._items.Where(i => i.NormalUnitPrice is not null).Sum(i => (i.NormalUnitPrice!.Value - i.UnitPrice) * i.Quantity);
            if (specialPrice) sale.MarkSpecialPrice(owner, difference);
            else sale.LinkCustomer(owner);
        }

        sale.Subtotal = sale._items.Sum(i => i.LineTotal);
        sale.ApplyDiscount(discount);
        sale.Total = sale.Subtotal - sale.DiscountAmount;

        // Every invoice total is a whole number of EGP (BD-13).
        if (decimal.Floor(sale.Total) != sale.Total)
            throw new BusinessRuleValidationException(
                "Invoice total must be a whole number of EGP. Use whole quantities for priced items.");

        // A short payment never becomes a debt by accident: the cashier must say so explicitly (AllowDebt).
        // Checked before any stock or cash moves, so a refusal leaves every object untouched.
        if (amountReceived is { } shortGiven && shortGiven >= 0 && shortGiven < sale.Total && !allowDebt)
            throw new BusinessRuleValidationException(FormattableString.Invariant($"Received amount is less than the invoice total. Remaining: {sale.Total - shortGiven:0.##}"));

        // Every refusal condition for the payment is checked here, BEFORE stock or cash moves (a refusal must leave
        // every object untouched, whoever saves afterwards).
        // Partly paid: only the cash really received goes into the drawer. The rest is a debt of a named customer.
        // An empty received amount, or one at least equal to the total, is a normal full payment.
        var received = sale.Total;
        if (amountReceived is { } given && given < sale.Total)
        {
            if (given < 0)
                throw new BusinessRuleValidationException("The received amount cannot be negative.");
            if (decimal.Round(given, 2) != given)
                throw new BusinessRuleValidationException("The received amount can have at most two decimal places.");
            var customer = debtCustomerName?.Trim();
            if (string.IsNullOrWhiteSpace(customer))
                throw new BusinessRuleValidationException("A customer name is required when the received amount is less than the total.");
            if (customer.Length > MaxCustomerNameLength)
                throw new BusinessRuleValidationException($"The customer name cannot exceed {MaxCustomerNameLength} characters.");
            received = given;
            sale.DebtCustomerName = customer;
            sale.DebtAmount = sale.Total - given;
        }

        // Nothing below this line can refuse for a payment reason.
        foreach (var line in products)
        {
            // A made item's own quantity is not a stock balance: its ingredients are taken out by the caller. Moving it
            // here would refuse the sale of any drink whose stock row was never filled (the intake screen refuses made
            // items on purpose, so the row can only be empty or wrong).
            if (line.Product.TrackStock && !line.IsMade)
            {
                line.Product.ApplyMovement(
                    StockMovementType.Sale,
                    line.Quantity,
                    staffId,
                    $"Sale {invoiceNumber}",
                    shiftId: shift.Id,
                    sourceType: nameof(Sale),
                    sourceId: sale.Id);
            }
        }

        if (received > 0)
        {
            shift.RecordCash(
                CashTransactionType.SaleCash,
                CashDirection.In,
                received,
                staffId,
                reason: $"Sale {invoiceNumber}",
                category: "Sale",
                sourceType: nameof(Sale),
                sourceId: sale.Id,
                idempotencyKey: $"sale:{sale.Id}");

            sale._payments.Add(new Payment(sale.Id, shift.Id, PaymentMethod.Cash, received, staffId));
        }

        sale.PaidTotal = received;
        sale.Status = SaleStatus.Paid;
        sale.PaidAt = GhostClock.UtcNow;
        return sale;
    }

    /// <summary>
    /// Full refund by an Admin (FR-55). Cash goes out of the given open shift. Items that are
    /// returned to stock add inventory back; others (for example spoiled goods) do not.
    /// </summary>
    /// <summary>How long after the sale a cashier may still take it back. Longer than this is an Admin decision.</summary>
    /// <summary>His rule (3 Dec 2026, 22:13): a refund is products only and only within five minutes of the sale, for every role.</summary>
    public static readonly TimeSpan RefundWindow = TimeSpan.FromMinutes(5);

    public static readonly TimeSpan StaffRefundWindow = RefundWindow;

    /// <summary>
    /// The cashier quick refund: for an immediate mistake only. Own invoice, own open shift, products only, within 5 minutes of the sale.
    /// Throws before anything changes. The Admin path does not call this.
    /// </summary>
    public void EnsureStaffRefundAllowed(Guid staffUserId, Shift openShift, DateTimeOffset now)
    {
        if (CreatedById != staffUserId)
            throw new BusinessRuleValidationException("You can refund only your own invoices.");
        if (openShift.StaffUserId != staffUserId || openShift.Id != ShiftId)
            throw new BusinessRuleValidationException("You can refund only invoices of your own open shift.");
        if (_items.Any(i => i.ItemType != SaleItemType.Product))
            throw new BusinessRuleValidationException("Only product invoices can be refunded by the cashier. Ask the Admin.");
        if (now - (PaidAt ?? CreatedAt) > StaffRefundWindow)
            throw new BusinessRuleValidationException("The 5 minute refund window has passed. Ask the Admin.");
    }

    /// <summary>
    /// Gives the money back and takes the goods back. The cash leaves the shift that is open now; when no shift is open it
    /// leaves the venue's treasury instead, through the cash-in the caller already recorded (owner, 11 Dec 2026), so a
    /// refund no longer waits for someone to open a shift.
    /// </summary>
    public void RefundAll(
        Guid adminId,
        string reason,
        bool returnToStock,
        Shift? cashShift,
        IReadOnlyDictionary<Guid, Product> products,
        IReadOnlySet<Guid>? madeProductIds = null,
        Guid? treasuryCashInId = null)
    {
        if (PaidTotal > 0 && (cashShift is null) == (treasuryCashInId is null))
            throw new BusinessRuleValidationException("A refund leaves through the open shift or through the treasury, not both and not neither.");

        if (Status != SaleStatus.Paid)
            throw new BusinessRuleValidationException("Only a paid invoice can be refunded.");

        if (DebtPaid > 0)
            throw new BusinessRuleValidationException("This invoice has debt payments recorded against it and cannot be refunded here. Settle it with the Admin manually.");

        // Cash is returned from the shift open NOW, not the invoice's own shift. Check before changing anything.
        if (cashShift is not null && cashShift.Status != ShiftStatus.Open)
            throw new BusinessRuleValidationException("A refund needs an open shift. Open a shift first.");

        if (string.IsNullOrWhiteSpace(reason))
            throw new BusinessRuleValidationException("A refund reason is required.");

        var trimmed = reason.Trim();
        if (trimmed.Length > MaxReasonLength)
            throw new BusinessRuleValidationException($"Reason cannot exceed {MaxReasonLength} characters.");

        // Every refusal condition first (owner, 6 Dec 2026): the goods go back and the cash goes out together or not at all.
        // The drawer must be able to cover the refund before any stock moves, or a retry would restore the goods twice.
        if (PaidTotal > 0 && cashShift is not null)
            cashShift.EnsureCashCanBeRecorded(CashTransactionType.Refund, CashDirection.Out, PaidTotal, adminId, $"Refund of {InvoiceNumber}: {trimmed}", "Refund");
        if (returnToStock)
        {
            foreach (var item in _items.Where(i => i.ItemType == SaleItemType.Product))
            {
                if (!products.TryGetValue(item.ProductId!.Value, out var checkedProduct))
                    throw new BusinessRuleValidationException("A product on the invoice was not found.");
                if (checkedProduct.TrackStock && !(madeProductIds is not null && madeProductIds.Contains(checkedProduct.Id)))
                    checkedProduct.EnsureCanApplyMovement(StockMovementType.SaleReturn, item.Quantity, item.UnitCostSnapshot);
            }
        }

        if (returnToStock)
        {
            foreach (var item in _items.Where(i => i.ItemType == SaleItemType.Product))
            {
                if (!products.TryGetValue(item.ProductId!.Value, out var product))
                    throw new BusinessRuleValidationException("A product on the invoice was not found.");

                if (!product.TrackStock)
                    continue;

                // A made drink was never in stock as a whole: putting one back would invent stock that no purchase
                // ever brought in. What the cup really used is a separate question for the owner (see the audit report).
                if (madeProductIds is not null && madeProductIds.Contains(product.Id))
                    continue;

                product.ApplyMovement(
                    StockMovementType.SaleReturn,
                    item.Quantity,
                    adminId,
                    $"Refund of {InvoiceNumber}: {trimmed}",
                    shiftId: cashShift?.Id,
                    unitCost: item.UnitCostSnapshot,
                    sourceType: nameof(Sale),
                    sourceId: Id);
            }
        }

        if (PaidTotal > 0 && cashShift is not null)
        {
            cashShift.RecordCash(
                CashTransactionType.Refund,
                CashDirection.Out,
                PaidTotal,
                adminId,
                reason: $"Refund of {InvoiceNumber}: {trimmed}",
                category: "Refund",
                sourceType: nameof(Sale),
                sourceId: Id,
                idempotencyKey: $"refund:{Id}");
        }

        _refunds.Add(new Refund(Id, cashShift?.Id, treasuryCashInId, PaidTotal, trimmed, adminId, returnToStock));
        Status = SaleStatus.Refunded;
        MarkAsUpdated();
    }

    /// <summary>Counts a print; any print after the first is a copy (FR-56).</summary>
    public bool RegisterPrint()
    {
        if (Status is not (SaleStatus.Paid or SaleStatus.Refunded))
            throw new BusinessRuleValidationException("Only a paid or refunded invoice can be printed.");

        var isCopy = PrintCount > 0;
        PrintCount++;
        MarkAsUpdated();
        return isCopy;
    }

    /// <summary>The most discount an invoice may carry: each kind of line has its own maximum percent.</summary>
    public static decimal MaxAllowedDiscount(decimal productSubtotal, decimal gamingSubtotal, decimal maxProductPercent, decimal maxGamingPercent)
        => productSubtotal * maxProductPercent / 100m + gamingSubtotal * maxGamingPercent / 100m;

    /// <summary>
    /// Validates a discount against the invoice subtotals and returns its amount. This is the single
    /// implementation of the discount rules: checkout applies it, and the price quote calls it too, so a
    /// quoted invoice always costs exactly what the quote said.
    /// </summary>
    public static decimal ComputeDiscountAmount(
        DiscountInput discount, decimal subtotal, decimal productSubtotal, decimal gamingSubtotal)
    {
        if (discount.ApprovedById == Guid.Empty)
            throw new BusinessRuleValidationException("A discount needs an Admin approval.");

        if (string.IsNullOrWhiteSpace(discount.Reason))
            throw new BusinessRuleValidationException("A discount reason is required.");

        if (discount.Value <= 0)
            throw new BusinessRuleValidationException("Discount must be greater than zero.");

        decimal amount;
        switch (discount.Type)
        {
            case DiscountType.Fixed:
                amount = discount.Value;
                break;
            case DiscountType.Percent:
                if (discount.Value > 100)
                    throw new BusinessRuleValidationException("Percent discount cannot exceed 100.");
                // Round the discount down so the invoice total stays a whole number.
                amount = decimal.Floor(subtotal * discount.Value / 100m);
                break;
            default:
                throw new BusinessRuleValidationException("Discount type is invalid.");
        }

        if (amount > subtotal)
            throw new BusinessRuleValidationException("Discount cannot exceed the subtotal.");

        if (discount.MaxProductPercent is < 0 or > 100 || discount.MaxGamingPercent is < 0 or > 100)
            throw new BusinessRuleValidationException("The maximum discount setting is invalid.");

        // The cap is per kind of line: products and gaming time each have their own maximum percent.
        var allowed = MaxAllowedDiscount(productSubtotal, gamingSubtotal, discount.MaxProductPercent, discount.MaxGamingPercent);
        if (amount > allowed)
            throw new BusinessRuleValidationException(
                $"This discount is above the maximum allowed ({discount.MaxProductPercent:0}% of products, {discount.MaxGamingPercent:0}% of gaming time; at most {allowed:0.##} on this invoice).");

        if (amount == subtotal && !discount.AllowZeroTotal)
            throw new BusinessRuleValidationException(
                "A discount that makes the invoice total zero is not allowed. An Admin can allow zero-total invoices in Settings.");

        return amount;
    }

    private void ApplyDiscount(DiscountInput? discount)
    {
        if (discount is null || discount.Type == DiscountType.None)
            return;

        var productSubtotal = _items.Where(i => i.ItemType != SaleItemType.Gaming).Sum(i => i.LineTotal);
        var gamingSubtotal = _items.Where(i => i.ItemType == SaleItemType.Gaming).Sum(i => i.LineTotal);

        DiscountAmount = ComputeDiscountAmount(discount, Subtotal, productSubtotal, gamingSubtotal);
        DiscountType = discount.Type;
        DiscountValue = discount.Value;
        DiscountReason = discount.Reason!.Trim();
        DiscountApprovedById = discount.ApprovedById;
    }
}
