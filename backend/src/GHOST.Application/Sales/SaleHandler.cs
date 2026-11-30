using GHOST.Domain.Common;
using System.Text.Json;
using GHOST.Application.Abstractions.Auditing;
using GHOST.Application.Abstractions.Persistence;
using GHOST.Application.Common.Exceptions;
using GHOST.Application.Common.Result;
using GHOST.Application.Settings;
using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Domain.Exceptions;

namespace GHOST.Application.Sales;

public sealed record SaleLineInput(Guid ProductId, decimal Quantity);

public sealed record DiscountRequest(DiscountType Type, decimal Value, string? Reason);

public sealed record CheckoutCommand(
    Guid ShiftId,
    Guid ActorUserId,
    bool ActorIsAdmin,
    IReadOnlyList<SaleLineInput> Lines,
    Guid? SessionId,
    DiscountRequest? Discount,
    string? IdempotencyKey,
    decimal? AmountReceived = null,
    string? CustomerName = null);

public sealed record SaleItemDto(
    string ItemType, string Description, decimal Quantity, decimal UnitPrice, decimal LineTotal);

public sealed record SaleDto(
    Guid Id,
    string InvoiceNumber,
    Guid ShiftId,
    Guid CreatedById,
    Guid? SessionId,
    string Status,
    decimal Subtotal,
    string DiscountType,
    decimal DiscountAmount,
    decimal Total,
    decimal PaidTotal,
    int PrintCount,
    DateTimeOffset CreatedAt,
    DateTimeOffset? PaidAt,
    IReadOnlyList<SaleItemDto> Items,
    decimal DebtAmount = 0m,
    decimal RefundedAmount = 0m);

public sealed record InvoicePrintDto(SaleDto Sale, bool IsCopy, string Label, GHOST.Application.Reads.SaleGamingDetailDto? Gaming = null);

/// <summary>Checkout, refund and print for invoices (SRS FR-50..57).</summary>
public sealed class SaleHandler
{
    private readonly ISaleRepository _sales;
    private readonly IProductRepository _products;
    private readonly IShiftRepository _shifts;
    private readonly ISessionRepository _sessions;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IAuditTrail _audit;
    private readonly IRejectionAudit? _rejections;
    private readonly ISettingsRepository? _settings;
    private readonly ISessionItemRepository? _sessionItems;

    public SaleHandler(
        ISaleRepository sales,
        IProductRepository products,
        IShiftRepository shifts,
        ISessionRepository sessions,
        IUnitOfWork unitOfWork,
        IAuditTrail audit,
        IRejectionAudit? rejections = null,
        ISettingsRepository? settings = null,
        ISessionItemRepository? sessionItems = null)
    {
        _sessionItems = sessionItems;
        _settings = settings;
        _rejections = rejections;
        _sales = sales;
        _products = products;
        _shifts = shifts;
        _sessions = sessions;
        _unitOfWork = unitOfWork;
        _audit = audit;
    }

    /// <summary>The Admin setting if it is stored and valid, otherwise the catalog default.</summary>
    private async Task<decimal> ReadSettingAsync(string key, CancellationToken cancellationToken)
    {
        var definition = SettingsCatalog.Find(key)!;
        if (_settings is null)
            return definition.Default;
        var row = await _settings.GetAsync(key, cancellationToken);
        return row is not null
               && decimal.TryParse(row.Value, System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var value)
               && value >= definition.Min && value <= definition.Max
            ? value
            : definition.Default;
    }

    private static bool SameCheckout(Sale existing, CheckoutCommand command)
        => existing.CreatedById == command.ActorUserId
           && existing.ShiftId == command.ShiftId
           // A null fingerprint exists only on invoices created before the fingerprint column (migration SaleRequestFingerprint).
           // A fingerprint stored before the discount reason was part of it is matched by the legacy form.
           && (existing.RequestFingerprint is null
               || existing.RequestFingerprint == Fingerprint(command)
               || existing.RequestFingerprint == LegacyFingerprint(command));

    /// <summary>Canonical hash of the request content (lines, session, discount type, value and reason). Order of lines does not matter.</summary>
    internal static string Fingerprint(CheckoutCommand command) => Hash(command, includeDiscountReason: true);

    /// <summary>The hash as it was before the discount reason was added. Only used to recognise invoices stored earlier.</summary>
    private static string LegacyFingerprint(CheckoutCommand command) => Hash(command, includeDiscountReason: false);

    private static string Hash(CheckoutCommand command, bool includeDiscountReason)
    {
        var lines = string.Join(";", command.Lines
            .OrderBy(l => l.ProductId)
            .Select(l => FormattableString.Invariant($"{l.ProductId:N}x{l.Quantity:0.####}")));
        var discount = command.Discount is { Type: not DiscountType.None } d
            ? FormattableString.Invariant($"{(int)d.Type}:{d.Value:0.####}")
              + (includeDiscountReason ? "|" + (d.Reason ?? string.Empty).Trim() : string.Empty)
            : "none";
        var raw = FormattableString.Invariant($"{command.ShiftId:N}|{command.SessionId:N}|{lines}|{discount}");
        // A partial payment changes what the request means, so it is part of the fingerprint; a full payment keeps the old hash.
        if (command.AmountReceived is not null || !string.IsNullOrWhiteSpace(command.CustomerName))
            raw += FormattableString.Invariant($"|recv:{command.AmountReceived:0.##}|{(command.CustomerName ?? string.Empty).Trim()}");
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(raw)));
    }

    /// <summary>
    /// F2: a price preview that follows the checkout's own rules step by step (session items merged in,
    /// the session's gaming charge, discount caps from the Admin settings, the whole-pound rule), so the
    /// number the cashier sees before paying is the number checkout will charge. Nothing is written:
    /// no invoice number is taken, no stock or drawer moves, no audit row. Checkout still re-validates
    /// price, stock and session state when the sale really happens.
    /// </summary>
    public async Task<Result<SaleQuoteDto>> QuoteAsync(
        QuoteCommand command,
        CancellationToken cancellationToken = default)
    {
        if (command.Discount is { Type: not DiscountType.None } && !command.ActorIsAdmin)
            return Result<SaleQuoteDto>.Failure("Only an Admin can apply a discount.");

        var shift = await _shifts.GetWithCashAsync(command.ShiftId, cancellationToken);
        if (shift is null)
            return Result<SaleQuoteDto>.Failure("Shift was not found.");

        // Same merge as checkout: products added to the session while it ran join its invoice lines.
        var saleLines = command.Lines.ToList();
        if (command.SessionId is { } linkedSession && _sessionItems is not null)
        {
            foreach (var item in await _sessionItems.ListActiveAsync(linkedSession, cancellationToken))
            {
                var at = saleLines.FindIndex(l => l.ProductId == item.ProductId);
                if (at >= 0) saleLines[at] = saleLines[at] with { Quantity = saleLines[at].Quantity + item.Quantity };
                else saleLines.Add(new SaleLineInput(item.ProductId, item.Quantity));
            }
        }

        var ids = saleLines.Select(l => l.ProductId).Distinct().ToList();
        var products = (await _products.GetManyAsync(ids, cancellationToken)).ToDictionary(p => p.Id);
        if (products.Count != ids.Count)
            return Result<SaleQuoteDto>.Failure("A product on the invoice was not found.");

        if (saleLines.Count == 0 && command.SessionId is null)
            return Result<SaleQuoteDto>.Failure("An invoice needs at least one item.");

        if (saleLines.Select(l => l.ProductId).Distinct().Count() != saleLines.Count)
            return Result<SaleQuoteDto>.Failure("Each product can appear only once per invoice.");

        decimal? gamingAmount = null;
        if (command.SessionId is { } sessionId)
        {
            var session = await _sessions.GetByIdAsync(sessionId, cancellationToken);
            if (session is null)
                return Result<SaleQuoteDto>.Failure("Session was not found.");

            if (session.NeedsReview)
                return Result<SaleQuoteDto>.Failure("This session is waiting for an Admin review after a power outage.");

            if (await _sales.SessionIsInvoicedAsync(sessionId, cancellationToken))
                return Result<SaleQuoteDto>.Failure("This session already has an invoice (a refunded invoice also counts, the session is not invoiced again).");

            if (session.Status != SessionStatus.Completed)
                return Result<SaleQuoteDto>.Failure("Only a completed session can be invoiced.");

            gamingAmount = session.GetTotalAmount();
        }

        var lines = new List<QuoteLineDto>();
        var warnings = new List<string>();
        foreach (var line in saleLines)
        {
            var product = products[line.ProductId];
            if (line.Quantity <= 0 || decimal.Round(line.Quantity, 3) != line.Quantity)
                return Result<SaleQuoteDto>.Failure("Quantity must be greater than zero.");

            if (!product.IsSellable)
                return Result<SaleQuoteDto>.Failure(
                    $"'{product.Name}' cannot be sold (waiting for an Admin price, or disabled).");

            // Same line pricing as SaleItem.ForProduct.
            var lineTotal = decimal.Round(line.Quantity * product.SalePrice, 2, MidpointRounding.AwayFromZero);
            var sufficient = !product.TrackStock || product.StockQuantity >= line.Quantity;
            if (!sufficient)
                warnings.Add(
                    $"Insufficient stock for '{product.Name}'. Available: {product.StockQuantity:N3}; requested: {line.Quantity:N3}. The checkout will refuse this sale until stock is added.");

            lines.Add(new QuoteLineDto(
                product.Id, product.Name, line.Quantity, product.SalePrice, lineTotal,
                product.TrackStock, product.StockQuantity, sufficient));
        }

        var productSubtotal = lines.Sum(l => l.LineTotal);
        var subtotal = productSubtotal + (gamingAmount ?? 0m);

        var discountAmount = 0m;
        if (command.Discount is { Type: not DiscountType.None } d)
        {
            var input = new Sale.DiscountInput(
                d.Type, d.Value, d.Reason, command.ActorUserId,
                await ReadSettingAsync(SettingsCatalog.MaxProductDiscountPercent, cancellationToken),
                await ReadSettingAsync(SettingsCatalog.MaxGamingDiscountPercent, cancellationToken),
                await ReadSettingAsync(SettingsCatalog.AllowZeroTotalInvoice, cancellationToken) == 1m);
            try
            {
                discountAmount = Sale.ComputeDiscountAmount(input, subtotal, productSubtotal, gamingAmount ?? 0m);
            }
            catch (BusinessRuleValidationException exception)
            {
                return Result<SaleQuoteDto>.Failure(exception.Message);
            }
        }

        var total = subtotal - discountAmount;

        // Same rule as checkout (BD-13): every invoice total is a whole number of EGP.
        if (decimal.Floor(total) != total)
            return Result<SaleQuoteDto>.Failure(
                "Invoice total must be a whole number of EGP. Use whole quantities for priced items.");

        return Result<SaleQuoteDto>.Success(
            new SaleQuoteDto(lines, command.SessionId, gamingAmount, subtotal, discountAmount, total, warnings));
    }

    public async Task<Result<SaleDto>> CheckoutCashAsync(
        CheckoutCommand command,
        CancellationToken cancellationToken = default)
    {
        var result = await CheckoutCoreAsync(command, cancellationToken);
        if (!result.IsSuccess)
            if (_rejections is not null) await _rejections.RejectedAsync(command.ActorUserId, "Sale.CheckoutRejected", "Shift", command.ShiftId, result.Error, cancellationToken);
        return result;
    }

    private async Task<Result<SaleDto>> CheckoutCoreAsync(
        CheckoutCommand command,
        CancellationToken cancellationToken)
    {
        // Same key again returns the original invoice instead of charging twice (FR-54).
        if (!string.IsNullOrWhiteSpace(command.IdempotencyKey))
        {
            var existing = await _sales.GetByIdempotencyKeyAsync(command.IdempotencyKey.Trim(), cancellationToken);
            if (existing is not null)
            {
                return SameCheckout(existing, command)
                    ? Result<SaleDto>.Success(ToDto(existing))
                    : Result<SaleDto>.Failure("This idempotency key was already used for a different invoice.");
            }
        }

        if (command.Discount is { Type: not DiscountType.None } && !command.ActorIsAdmin)
            return Result<SaleDto>.Failure("Only an Admin can apply a discount.");

        var shift = await _shifts.GetWithCashAsync(command.ShiftId, cancellationToken);
        if (shift is null)
            return Result<SaleDto>.Failure("Shift was not found.");

        // Products added to the session while it ran join this invoice here, once: a session is invoiced once, so they cannot repeat.
        var saleLines = command.Lines.ToList();
        if (command.SessionId is { } linkedSession && _sessionItems is not null)
        {
            foreach (var item in await _sessionItems.ListActiveAsync(linkedSession, cancellationToken))
            {
                var at = saleLines.FindIndex(l => l.ProductId == item.ProductId);
                if (at >= 0) saleLines[at] = saleLines[at] with { Quantity = saleLines[at].Quantity + item.Quantity };
                else saleLines.Add(new SaleLineInput(item.ProductId, item.Quantity));
            }
        }

        var ids = saleLines.Select(l => l.ProductId).Distinct().ToList();
        var products = (await _products.GetManyAsync(ids, cancellationToken)).ToDictionary(p => p.Id);
        if (products.Count != ids.Count)
            return Result<SaleDto>.Failure("A product on the invoice was not found.");

        Sale.GamingLine? gaming = null;
        if (command.SessionId is { } sessionId)
        {
            var session = await _sessions.GetByIdAsync(sessionId, cancellationToken);
            if (session is null)
                return Result<SaleDto>.Failure("Session was not found.");

            if (session.NeedsReview)
                return Result<SaleDto>.Failure("This session is waiting for an Admin review after a power outage.");

            if (await _sales.SessionIsInvoicedAsync(sessionId, cancellationToken))
                return Result<SaleDto>.Failure("This session already has an invoice (a refunded invoice also counts, the session is not invoiced again).");

            gaming = new Sale.GamingLine(session, "Gaming session");
        }

        string? invoiceNumber = null;
        try
        {
            invoiceNumber = await _sales.NextInvoiceNumberAsync(GhostClock.UtcNow, cancellationToken);

            var discount = command.Discount is { Type: not DiscountType.None } d
                ? new Sale.DiscountInput(d.Type, d.Value, d.Reason, command.ActorUserId,
                    await ReadSettingAsync(SettingsCatalog.MaxProductDiscountPercent, cancellationToken),
                    await ReadSettingAsync(SettingsCatalog.MaxGamingDiscountPercent, cancellationToken),
                    await ReadSettingAsync(SettingsCatalog.AllowZeroTotalInvoice, cancellationToken) == 1m)
                : null;

            var sale = Sale.CheckoutCash(
                shift,
                command.ActorUserId,
                invoiceNumber,
                saleLines.Select(l => new Sale.ProductLine(products[l.ProductId], l.Quantity)).ToList(),
                gaming,
                discount,
                command.IdempotencyKey,
                command.AmountReceived,
                command.CustomerName);

            sale.SetRequestFingerprint(Fingerprint(command));
            await _sales.AddAsync(sale, cancellationToken);

            _audit.Record(
                command.ActorUserId,
                discount is null ? "Sale.Paid" : "Sale.PaidWithDiscount",
                "Sale",
                sale.Id.ToString(),
                JsonSerializer.Serialize(new
                {
                    sale.InvoiceNumber,
                    sale.Subtotal,
                    sale.DiscountAmount,
                    sale.Total,
                    sale.DiscountReason
                }));

            if (sale.DebtAmount > 0)
                _audit.Record(
                    command.ActorUserId,
                    "Debt.Created",
                    "Sale",
                    sale.Id.ToString(),
                    JsonSerializer.Serialize(new { sale.InvoiceNumber, customer = sale.DebtCustomerName, debt = sale.DebtAmount, received = sale.PaidTotal, sale.Total }));

            await _unitOfWork.SaveChangesAsync(cancellationToken);
            return Result<SaleDto>.Success(ToDto(sale));
        }
        catch (BusinessRuleValidationException exception)
        {
            await RecordUnusedNumberAsync(command, invoiceNumber, exception.Message, cancellationToken);
            return Result<SaleDto>.Failure(exception.Message);
        }
        catch (PersistenceConflictException)
        {
            // Two identical requests at the same instant (double tap, retry after timeout): the other one
            // won the unique index on the idempotency key. Return its invoice instead of an error.
            if (!string.IsNullOrWhiteSpace(command.IdempotencyKey))
            {
                var winner = await _sales.GetByIdempotencyKeyAsync(command.IdempotencyKey.Trim(), cancellationToken);
                if (winner is not null && SameCheckout(winner, command))
                {
                    await RecordUnusedNumberAsync(command, invoiceNumber,
                        "Another request with the same idempotency key created the invoice first.", cancellationToken);
                    return Result<SaleDto>.Success(ToDto(winner));
                }
            }

            await RecordUnusedNumberAsync(command, invoiceNumber,
                "The save conflicted (stock or drawer changed).", cancellationToken);
            return Result<SaleDto>.Failure(
                "The stock or the drawer changed while you were selling. Please try again.");
        }
    }

    /// <summary>
    /// A number was taken from the sequence but no invoice used it. Record why, in its own save, so the gap report can
    /// tell a gap with a known reason from one with no record. This is a note about a number, not an invoice or a sale.
    /// </summary>
    private async Task RecordUnusedNumberAsync(
        CheckoutCommand command, string? invoiceNumber, string reason, CancellationToken cancellationToken)
    {
        if (invoiceNumber is null || _rejections is null)
            return;

        await _rejections.RecordAsync(
            command.ActorUserId, InvoiceNumberGaps.UnusedNumberAction, InvoiceNumberGaps.UnusedNumberEntityType,
            invoiceNumber, reason, cancellationToken);
    }

    public async Task<Result<SaleDto>> RefundAsync(
        Guid saleId,
        Guid adminUserId,
        string reason,
        bool returnToStock,
        Guid? cashShiftId,
        CancellationToken cancellationToken = default)
    {
        var result = await RefundCoreAsync(saleId, adminUserId, reason, returnToStock, cashShiftId, cancellationToken);
        if (!result.IsSuccess)
            if (_rejections is not null) await _rejections.RejectedAsync(adminUserId, "Sale.RefundRejected", "Sale", saleId, result.Error, cancellationToken);
        return result;
    }

    private async Task<Result<SaleDto>> RefundCoreAsync(
        Guid saleId,
        Guid adminUserId,
        string reason,
        bool returnToStock,
        Guid? requestedShiftId,
        CancellationToken cancellationToken)
    {
        var sale = await _sales.GetAsync(saleId, cancellationToken);
        if (sale is null)
            return Result<SaleDto>.Failure("Invoice was not found.");

        // The server decides where the cash comes from: the shift that is open right now, whoever owns it (the venue
        // has one till and one open shift). The Admin is recorded as the approver. A shift id sent by the client is
        // only a check; it can never choose a different shift.
        var openShifts = await _shifts.GetOpenShiftsWithCashAsync(cancellationToken);
        if (openShifts.Count == 0)
            return Result<SaleDto>.Failure("A refund needs an open shift. Open a shift first.");
        if (openShifts.Count > 1)
        {
            // Unexpected state: never guess which shift the cash should leave from.
            if (_rejections is not null) await _rejections.RejectedAsync(adminUserId, "Sale.RefundRejected", "Sale", saleId, "More than one open shift.", cancellationToken);
            return Result<SaleDto>.Failure("More than one shift is open. Close the extra shift before refunding.");
        }
        var shift = openShifts[0];
        if (requestedShiftId is { } requested && requested != shift.Id)
            return Result<SaleDto>.Failure("That shift is not allowed for this refund. Refunds post to the shift that is open now.");

        var ids = sale.Items.Where(i => i.ProductId is not null).Select(i => i.ProductId!.Value).Distinct().ToList();
        var products = (await _products.GetManyAsync(ids, cancellationToken)).ToDictionary(p => p.Id);

        try
        {
            sale.RefundAll(adminUserId, reason, returnToStock, shift, products);

            _audit.Record(
                adminUserId,
                "Sale.Refunded",
                "Sale",
                sale.Id.ToString(),
                JsonSerializer.Serialize(new { sale.InvoiceNumber, amount = sale.PaidTotal, returnToStock, reason, cashShiftId = shift.Id }));

            await _unitOfWork.SaveChangesAsync(cancellationToken);
            return Result<SaleDto>.Success(ToDto(sale));
        }
        catch (BusinessRuleValidationException exception)
        {
            return Result<SaleDto>.Failure(exception.Message);
        }
        catch (PersistenceConflictException)
        {
            return Result<SaleDto>.Failure("The stock or the drawer changed. Please try again.");
        }
    }

    /// <summary>Counts a print and says whether it must be labelled as a copy (FR-56).</summary>
    public async Task<Result<InvoicePrintDto>> PrintAsync(
        Guid saleId,
        Guid actorUserId,
        CancellationToken cancellationToken = default)
    {
        var sale = await _sales.GetAsync(saleId, cancellationToken);
        if (sale is null)
            return Result<InvoicePrintDto>.Failure("Invoice was not found.");

        try
        {
            var isCopy = sale.RegisterPrint();
            _audit.Record(
                actorUserId,
                isCopy ? "Sale.Reprinted" : "Sale.Printed",
                "Sale",
                sale.Id.ToString(),
                JsonSerializer.Serialize(new { sale.InvoiceNumber, sale.PrintCount }));

            await _unitOfWork.SaveChangesAsync(cancellationToken);
            return Result<InvoicePrintDto>.Success(new InvoicePrintDto(ToDto(sale), isCopy, isCopy ? "نسخة" : "أصل"));
        }
        catch (BusinessRuleValidationException exception)
        {
            return Result<InvoicePrintDto>.Failure(exception.Message);
        }
        catch (PersistenceConflictException)
        {
            return Result<InvoicePrintDto>.Failure("Please try printing again.");
        }
    }

    public async Task<Result<SaleDto>> GetAsync(Guid saleId, CancellationToken cancellationToken = default)
    {
        var sale = await _sales.GetAsync(saleId, cancellationToken);
        return sale is null
            ? Result<SaleDto>.Failure("Invoice was not found.")
            : Result<SaleDto>.Success(ToDto(sale));
    }

    public async Task<IReadOnlyList<SaleDto>> ListAsync(
        Guid? shiftId,
        SaleStatus? status,
        Guid? createdById,
        CancellationToken cancellationToken = default)
        => (await _sales.ListAsync(shiftId, status, createdById, cancellationToken)).Select(ToDto).ToList();

    public async Task<(IReadOnlyList<SaleDto> Items, int Total)> ListPageAsync(
        Guid? shiftId, SaleStatus? status, Guid? createdById, int page, int pageSize,
        string? search = null, DateTimeOffset? from = null, DateTimeOffset? to = null, CancellationToken cancellationToken = default)
    {
        pageSize = Math.Clamp(pageSize, 1, 200);
        page = Math.Max(1, page);
        var (items, total) = await _sales.ListPageAsync(shiftId, status, createdById, (page - 1) * pageSize, pageSize, search, from, to, cancellationToken);
        return (items.Select(ToDto).ToList(), total);
    }

    public static SaleDto ToDto(Sale s) => new(
        s.Id, s.InvoiceNumber, s.ShiftId, s.CreatedById, s.SessionId, s.Status.ToString(), s.Subtotal,
        s.DiscountType.ToString(), s.DiscountAmount, s.Total, s.PaidTotal, s.PrintCount, s.CreatedAt, s.PaidAt,
        s.Items.Select(i => new SaleItemDto(i.ItemType.ToString(), i.DescriptionSnapshot, i.Quantity, i.UnitPrice, i.LineTotal)).ToList(),
        s.Status == SaleStatus.Refunded ? 0m : s.DebtAmount,
        s.Refunds.Sum(r => r.Amount));
}
