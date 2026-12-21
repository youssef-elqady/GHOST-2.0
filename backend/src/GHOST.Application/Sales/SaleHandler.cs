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

using GHOST.Application.Inventory;
namespace GHOST.Application.Sales;

public sealed record SaleLineInput(Guid ProductId, decimal Quantity);

public sealed record DiscountRequest(DiscountType Type, decimal Value, string? Reason);

public sealed record DiscountPolicyDto(bool StaffDiscountAllowed, decimal MaxProductPercent, decimal MaxGamingPercent);

public sealed record CheckoutCommand(
    Guid ShiftId,
    Guid ActorUserId,
    bool ActorIsAdmin,
    IReadOnlyList<SaleLineInput> Lines,
    Guid? SessionId,
    DiscountRequest? Discount,
    string? IdempotencyKey,
    decimal? AmountReceived = null,
    string? CustomerName = null,
    Guid? CustomerId = null,
    bool SpecialPrice = false,
    bool AllowDebt = false,
    // The drinks a cancelled session kept (owner, 6 Dec 2026). This invoice charges them, so it also settles them.
    IReadOnlyList<Guid>? CarriedItemIds = null);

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
    decimal RefundedAmount = 0m,
    bool IsSpecialPrice = false,
    Guid? CustomerId = null);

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
    private readonly GHOST.Application.Customers.ICustomerStore? _customers;
    private readonly IStockWriteGate _gate;
    private readonly IWriteTransaction _tx;
    private readonly GHOST.Application.Catalog.ICatalogStore? _catalog;
    private readonly GHOST.Application.Cash.ITreasuryRepository? _treasury;

    public SaleHandler(
        ISaleRepository sales,
        IProductRepository products,
        IShiftRepository shifts,
        ISessionRepository sessions,
        IUnitOfWork unitOfWork,
        IAuditTrail audit,
        IStockWriteGate stockWriteGate,
        IRejectionAudit? rejections = null,
        ISettingsRepository? settings = null,
        ISessionItemRepository? sessionItems = null,
        GHOST.Application.Customers.ICustomerStore? customers = null,
        IWriteTransaction? writeTransaction = null,
        GHOST.Application.Catalog.ICatalogStore? catalog = null,
        GHOST.Application.Cash.ITreasuryRepository? treasury = null)
    {
        _treasury = treasury;
        _gate = stockWriteGate;
        _catalog = catalog;
        _customers = customers;
        _tx = writeTransaction ?? NoWriteTransaction.Instance;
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
    /// <summary>What the cashier screen needs to know before it offers a discount box (staff discount is Admin-toggled).</summary>
    public async Task<DiscountPolicyDto> GetDiscountPolicyAsync(CancellationToken cancellationToken = default)
        => new(await ReadSettingAsync(SettingsCatalog.AllowStaffDiscount, cancellationToken) == 1m,
               await ReadSettingAsync(SettingsCatalog.MaxProductDiscountPercent, cancellationToken),
               await ReadSettingAsync(SettingsCatalog.MaxGamingDiscountPercent, cancellationToken));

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
        // The beneficiary and the special flag change what the request means; plain requests keep the old hash.
        if (command.CustomerId is not null || command.SpecialPrice)
            raw += FormattableString.Invariant($"|cust:{command.CustomerId:N}|special:{command.SpecialPrice}");
        // Choosing to record the shortage as a debt changes what the request means; plain requests keep the old hash.
        if (command.AllowDebt)
            raw += "|debt:1";
        // The carried drinks this invoice settles change what it means (they are marked charged by it); plain requests keep the old hash.
        if (command.CarriedItemIds is { Count: > 0 } carriedIds)
            raw += "|carried:" + string.Join(",", carriedIds.Select(id => id.ToString("N")).OrderBy(id => id, StringComparer.Ordinal));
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
        if (command.Discount is { Type: not DiscountType.None } && !command.ActorIsAdmin
            && await ReadSettingAsync(SettingsCatalog.AllowStaffDiscount, cancellationToken) != 1m)
            return Result<SaleQuoteDto>.Failure("Only an Admin can apply a discount.");

        // The quote only asks whether the shift exists, so it reads the shift without its cash movements (owner, 8 Dec
        // 2026, the scoped 1205 work): loading the drawer's rows for a preview was a read that took locks on rows the
        // checkout then had to wait for, for figures the preview never uses.
        var shift = await _shifts.GetAsync(command.ShiftId, cancellationToken);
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

        var warnings = new List<string>();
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

            // A running session can be previewed, so the cashier can tell the customer the amount before the session is
            // closed. Checkout keeps its own rule and still refuses anything that is not Completed.
            if (session.Status is not (SessionStatus.Completed or SessionStatus.Active))
                return Result<SaleQuoteDto>.Failure("Only a completed session can be invoiced.");

            gamingAmount = session.GetTotalAmount();
            if (session.Status == SessionStatus.Active)
                warnings.Add("The session is still running: this amount is an estimate until the session is closed.");
        }

        var lines = new List<QuoteLineDto>();
        foreach (var line in saleLines)
        {
            var product = products[line.ProductId];
            if (line.Quantity <= 0 || decimal.Round(line.Quantity, 3) != line.Quantity)
                return Result<SaleQuoteDto>.Failure("Quantity must be greater than zero.");

            if (!product.IsSellable)
                return Result<SaleQuoteDto>.Failure(
                    $"'{product.Name}' cannot be sold (waiting for an Admin price, or disabled).");

            // Same line pricing as SaleItem.ForProduct, including the admin's special price when the cashier ticked it,
            // and never above the shelf price: a price cut can leave the special price higher (SaleItem.ForProduct).
            var unitPrice = command.SpecialPrice && product.SpecialPrice is { } listed && listed < product.SalePrice
                ? listed
                : product.SalePrice;
            var lineTotal = decimal.Round(line.Quantity * unitPrice, 2, MidpointRounding.AwayFromZero);
            var sufficient = !product.TrackStock || product.StockQuantity >= line.Quantity;
            if (!sufficient)
                warnings.Add(
                    $"Insufficient stock for '{product.Name}'. Available: {product.StockQuantity:N3}; requested: {line.Quantity:N3}. The checkout will refuse this sale until stock is added.");

            lines.Add(new QuoteLineDto(
                product.Id, product.Name, line.Quantity, unitPrice, lineTotal,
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
        // Owner, 12 Dec 2026: do not keep the transaction open for work that has nothing to do with saving. The setting
        // read and the customer read take no locks and are not part of the write, so they happen BEFORE the transaction
        // opens. Only the work that must be consistent with the write runs inside it.
        if (command.Discount is { Type: not DiscountType.None } && !command.ActorIsAdmin
            && await ReadSettingAsync(SettingsCatalog.AllowStaffDiscount, cancellationToken) != 1m)
            return Result<SaleDto>.Failure("Only an Admin can apply a discount.");

        // The beneficiary / debtor is a person from the customers list. Prices are never taken from the request: a special
        // price is read from the admin's list on the server, and only when the cashier ticked the box and named the person.
        string? customerName = command.CustomerName;
        if (command.SpecialPrice && command.CustomerId is null)
            return Result<SaleDto>.Failure("A special price needs the beneficiary's name.");
        if (command.CustomerId is { } pickedId)
        {
            var person = _customers is null ? null : await _customers.GetAsync(pickedId, cancellationToken);
            if (person is null)
                return Result<SaleDto>.Failure("The customer was not found.");
            customerName = person.Name;
        }

        // One explicit transaction for the write. Lock order (docs/design/DEADLOCK-1205-DESIGN-AR.md): key, Shift, Products by Id.
        // It is rolled back on every exit that did not commit. A deadlock (1205) is retried by the caller around this WHOLE method.
        await _tx.BeginAsync(cancellationToken);
        try
        {
            return await CheckoutLockedAsync(command, customerName, cancellationToken);
        }
        finally
        {
            await _tx.RollbackAsync();
        }
    }

    private async Task<Result<SaleDto>> CheckoutLockedAsync(
        CheckoutCommand command,
        string? customerName,
        CancellationToken cancellationToken)
    {
        // The stocktake gate first: shared, so sales keep running side by side, and a count start waits for this sale to
        // commit before it reads the shelf. Nothing is written before it is granted.
        var gate = await _gate.EnterAsync(StockWriteKind.Movement, cancellationToken);
        if (!gate.Acquired)
            return Result<SaleDto>.Failure(gate.Error!);

        var key = string.IsNullOrWhiteSpace(command.IdempotencyKey) ? null : command.IdempotencyKey.Trim();
        if (key is not null)
        {
            if (await _tx.AcquireKeyLockAsync(IdempotencyLockNames.Sale(key), cancellationToken) == KeyLockResult.TimedOut)
                return Result<SaleDto>.Failure("Another request with the same idempotency key is still running. Wait a moment and send the same request again with the same idempotency key.");

            // Same key again returns the original invoice instead of charging twice (FR-54). Checked AFTER the key lock, so a request
            // that waited for the first one sees its committed invoice and writes nothing.
            var existing = await _sales.GetByIdempotencyKeyAsync(key, cancellationToken);
            if (existing is not null)
            {
                return SameCheckout(existing, command)
                    ? Result<SaleDto>.Success(ToDto(existing))
                    : Result<SaleDto>.Failure("This idempotency key was already used for a different invoice.");
            }
        }

        await _tx.LockShiftAsync(command.ShiftId, cancellationToken);
        // The shift row alone: the drawer's balance lives on the row (ExpectedCash), so loading its whole cash ledger under
        // the lock was reading more than the write needs, and the read grows with the length of the shift.
        var shift = await _shifts.GetAsync(command.ShiftId, cancellationToken);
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
        Func<IReadOnlyCollection<Guid>, CancellationToken, Task<IReadOnlyList<GHOST.Domain.Entities.RecipeLine>>> loadRecipes =
            _catalog is null
                ? (_, _) => Task.FromResult<IReadOnlyList<GHOST.Domain.Entities.RecipeLine>>(Array.Empty<GHOST.Domain.Entities.RecipeLine>())
                // Owner, 6 Dec 2026: a recipe loads as a draft and deducts nothing until the venue approves it, so a sale
                // reads only approved recipes. A drink on a draft recipe sells with no ingredient deduction.
                : (productIds, ct) => _catalog.GetApprovedRecipesAsync(productIds, ct);

        // Recipe ingredients are locked in the same ordered pass as the sold products, so two sales that use the same
        // ingredient queue instead of deadlocking or overwriting each other's stock balance.
        IReadOnlyList<GHOST.Domain.Entities.RecipeLine> recipes = await loadRecipes(ids, cancellationToken);
        var soldQuantities = saleLines.GroupBy(l => l.ProductId).ToDictionary(g => g.Key, g => g.Sum(l => l.Quantity));
        var withRecipe = recipes.Select(r => r.ProductId).ToHashSet();
        // A mixed cup names other drinks, so the real stock is only known after walking every level down to ingredients.
        var neededStock = (await RecipeExpansion.ToIngredientsAsync(
            soldQuantities.Where(pair => withRecipe.Contains(pair.Key)).ToDictionary(pair => pair.Key, pair => pair.Value),
            loadRecipes, cancellationToken)).ToDictionary(pair => pair.Key, pair => pair.Value);
        await _tx.LockProductsAsync(ids.Concat(neededStock.Keys).Distinct().ToList(), cancellationToken);
        var products = (await _products.GetManyAsync(ids, cancellationToken)).ToDictionary(p => p.Id);
        if (products.Count != ids.Count)
            return Result<SaleDto>.Failure("A product on the invoice was not found.");

        var carried = await LoadCarriedItemsAsync(command, saleLines, cancellationToken);
        if (!carried.IsSuccess)
            return Result<SaleDto>.Failure(carried.Error ?? "The carried drinks on this invoice could not be read.");
        var carriedItems = carried.Value ?? Array.Empty<GHOST.Domain.Entities.SessionItem>();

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
        var commitStarted = false;
        try
        {
            invoiceNumber = await _sales.NextInvoiceNumberAsync(GhostClock.UtcNow, cancellationToken);
            var recipeCosts = await ComputeRecipeCostsAsync(soldQuantities.Keys.ToList(), recipes, loadRecipes, cancellationToken);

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
                saleLines.Select(l => new Sale.ProductLine(products[l.ProductId], l.Quantity, recipeCosts.TryGetValue(l.ProductId, out var recipeCost) ? recipeCost : (decimal?)null, withRecipe.Contains(l.ProductId))).ToList(),
                gaming,
                discount,
                command.IdempotencyKey,
                command.AmountReceived,
                customerName,
                command.CustomerId,
                command.SpecialPrice,
                command.AllowDebt);

            // A debt typed by name only (older clients) is attached to a person on the customers list, so staff see it grouped.
            if (sale.DebtAmount > 0 && sale.CustomerId is null && _customers is not null && !string.IsNullOrWhiteSpace(customerName))
            {
                var foldedName = NameNormalizer.Fold(customerName);
                var person = await _customers.FindByNormalizedNameAsync(foldedName, cancellationToken);
                if (person is null)
                {
                    person = Customer.Create(customerName, null, command.ActorUserId);
                    await _customers.AddAsync(person, cancellationToken);
                }
                sale.LinkCustomer(person.Id);
            }

            sale.SetRequestFingerprint(Fingerprint(command));
            await _sales.AddAsync(sale, cancellationToken);
            await ConsumeRecipesAsync(sale, neededStock, command, cancellationToken);

            // The drinks a cancelled session kept leave the till in the same transaction that charged them: if this save
            // rolls back they stay on the list, so a drink can never be marked charged by an invoice that was not written.
            if (carriedItems.Count > 0)
            {
                foreach (var item in carriedItems)
                    item.Remove(command.ActorUserId);
                _audit.Record(
                    command.ActorUserId,
                    "Session.CarriedDrinksCharged",
                    "Sale",
                    sale.Id.ToString(),
                    JsonSerializer.Serialize(new
                    {
                        sale.InvoiceNumber,
                        items = carriedItems.Select(i => new { itemId = i.Id, i.SessionId, i.ProductId, i.Quantity })
                    }));
            }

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
            // From here the result may be unknown (commit done, answer lost). Never write an "unused number" note after this point:
            // the number may well be used. The same key finds the invoice on the next request.
            commitStarted = true;
            await _tx.CommitAsync(cancellationToken);
            return Result<SaleDto>.Success(ToDto(sale));
        }
        catch (BusinessRuleValidationException exception)
        {
            await _tx.RollbackAsync();
            await RecordUnusedNumberAsync(command, invoiceNumber, exception.Message, cancellationToken);
            return Result<SaleDto>.Failure(exception.Message);
        }
        catch (PersistenceConflictException)
        {
            // Not expected under the key lock (only when two keys are equal for the unique index but not for the lock).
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
        catch (Exception) when (invoiceNumber is not null && !commitStarted)
        {
            // Any other failure after a number was taken (for example a deadlock victim, which the caller retries as a whole):
            // the attempt is rolled back, so the number is a gap. Record why, outside the rolled-back transaction, then let it propagate.
            await _tx.RollbackAsync();
            await RecordUnusedNumberAsync(command, invoiceNumber,
                "The attempt failed after the number was taken and was rolled back (for example a deadlock, retried as a whole).", CancellationToken.None);
            throw;
        }
    }

    /// <summary>
    /// Takes the recipe ingredients out of stock for what was sold. One movement per ingredient per sale. An ingredient may go
    /// below zero (sell and flag): the sale is never blocked because a bag was not counted. A drink with no recipe changes nothing.
    /// </summary>
    /// <summary>
    /// Cost of one serving of every sold product that has a recipe: the sum of quantity x the ingredient's average cost right now.
    /// Read after the ingredient rows are locked and before they are consumed, so the snapshot is the cost the shop really paid.
    /// A product with no recipe is absent from the result and keeps its own average cost.
    /// </summary>
    private async Task<Dictionary<Guid, decimal>> ComputeRecipeCostsAsync(
        IReadOnlyList<Guid> soldProductIds,
        IReadOnlyList<GHOST.Domain.Entities.RecipeLine> recipes,
        Func<IReadOnlyCollection<Guid>, CancellationToken, Task<IReadOnlyList<GHOST.Domain.Entities.RecipeLine>>> loadRecipes,
        CancellationToken cancellationToken)
    {
        var costs = new Dictionary<Guid, decimal>();
        if (recipes.Count == 0)
            return costs;
        var withRecipe = recipes.Select(r => r.ProductId).ToHashSet();
        var perServing = new Dictionary<Guid, IReadOnlyDictionary<Guid, decimal>>();
        foreach (var productId in soldProductIds.Where(withRecipe.Contains))
            perServing[productId] = await RecipeExpansion.ToIngredientsAsync(
                new Dictionary<Guid, decimal> { [productId] = 1m }, loadRecipes, cancellationToken);
        var ingredientIds = perServing.Values.SelectMany(leaves => leaves.Keys).Distinct().ToList();
        var ingredients = (await _products.GetManyAsync(ingredientIds, cancellationToken)).ToDictionary(p => p.Id);
        foreach (var (productId, leaves) in perServing)
            costs[productId] = decimal.Round(
                leaves.Sum(leaf => ingredients.TryGetValue(leaf.Key, out var ingredient) ? leaf.Value * ingredient.AvgCost : 0m),
                4, MidpointRounding.AwayFromZero);
        return costs;
    }

    /// <summary>
    /// The drinks a cancelled session kept (owner, 6 Dec 2026), checked against the invoice that is about to charge them.
    /// Each row must still be an uncharged item of a cancelled session, and the invoice must carry at least its quantity of
    /// that product - so an invoice can never mark a carried drink charged without charging it, and a carried drink can
    /// never be charged twice (once settled, it is no longer listed).
    /// </summary>
    private async Task<Result<IReadOnlyList<GHOST.Domain.Entities.SessionItem>>> LoadCarriedItemsAsync(
        CheckoutCommand command,
        IReadOnlyList<SaleLineInput> saleLines,
        CancellationToken cancellationToken)
    {
        if (command.CarriedItemIds is not { Count: > 0 } ids)
            return Result<IReadOnlyList<GHOST.Domain.Entities.SessionItem>>.Success(Array.Empty<GHOST.Domain.Entities.SessionItem>());

        if (_sessionItems is null)
            return Result<IReadOnlyList<GHOST.Domain.Entities.SessionItem>>.Failure(
                "Carried drinks are not available in this setup.");

        var distinct = ids.Distinct().ToList();
        if (distinct.Count != ids.Count)
            return Result<IReadOnlyList<GHOST.Domain.Entities.SessionItem>>.Failure(
                "A carried drink appears twice on this invoice. Reload the till and try again.");

        var items = await _sessionItems.GetManyAsync(distinct, cancellationToken);
        if (items.Count != distinct.Count)
            return Result<IReadOnlyList<GHOST.Domain.Entities.SessionItem>>.Failure(
                "A carried drink on this invoice was not found. Reload the till and try again.");

        var sessions = new Dictionary<Guid, GHOST.Domain.Entities.Session?>();
        foreach (var item in items)
        {
            if (item.IsRemoved)
                return Result<IReadOnlyList<GHOST.Domain.Entities.SessionItem>>.Failure(
                    "A carried drink on this invoice was already charged by another invoice. Reload the till and try again.");

            if (!sessions.TryGetValue(item.SessionId, out var session))
            {
                session = await _sessions.GetByIdAsync(item.SessionId, cancellationToken);
                sessions[item.SessionId] = session;
            }

            if (session is null || session.Status != SessionStatus.Cancelled)
                return Result<IReadOnlyList<GHOST.Domain.Entities.SessionItem>>.Failure(
                    "A carried drink on this invoice does not belong to a cancelled session. Reload the till and try again.");
        }

        // The invoice has to carry what it settles: same product, at least the quantity the cancelled session kept.
        var carriedPerProduct = items.GroupBy(i => i.ProductId).ToDictionary(g => g.Key, g => g.Sum(i => i.Quantity));
        foreach (var (productId, quantity) in carriedPerProduct)
        {
            var onInvoice = saleLines.Where(l => l.ProductId == productId).Sum(l => l.Quantity);
            if (onInvoice < quantity)
                return Result<IReadOnlyList<GHOST.Domain.Entities.SessionItem>>.Failure(
                    "The invoice does not carry every drink the cancelled session kept. Add them to the invoice, then charge.");
        }

        return Result<IReadOnlyList<GHOST.Domain.Entities.SessionItem>>.Success(items);
    }

    private async Task ConsumeRecipesAsync(Sale sale, IReadOnlyDictionary<Guid, decimal> neededStock, CheckoutCommand command, CancellationToken cancellationToken)
    {
        // The ingredient rows were locked with the sold products (same ascending-Id statement list) before they are read here.
        if (neededStock.Count == 0)
            return;
        var ingredients = (await _products.GetManyAsync(neededStock.Keys.ToList(), cancellationToken)).ToDictionary(p => p.Id);
        foreach (var (ingredientId, quantity) in neededStock)
        {
            // The local is assigned on every path before it is read. Written inside the short-circuit condition instead,
            // a mutant that removes or rewrites that condition leaves the local unassigned, the mutated code does not
            // compile, and the mutation run cannot judge it. The dictionary never holds a null product, so a miss and a
            // null are the same case, and the outcome is unchanged.
            ingredients.TryGetValue(ingredientId, out var ingredient);
            if (quantity <= 0 || ingredient is null)
                continue;
            if (!ingredient.IsIngredient && !ingredient.IsSellable)
                continue;
            // A can that is also sold on its own keeps one stock row. It may never go negative like a bulk
            // ingredient, because the shop cannot sell what it does not have; refuse with a message that names it.
            if (!ingredient.IsIngredient && ingredient.TrackStock && ingredient.StockQuantity < quantity)
                throw new BusinessRuleValidationException(
                    $"Insufficient stock for '{ingredient.Name}'. Available: {ingredient.StockQuantity:N3}; needed by the recipe: {quantity:N3}. Add stock, then retry the sale.");
            ingredient.ConsumeForRecipe(quantity, command.ActorUserId, $"Sale {sale.InvoiceNumber}", command.ShiftId, nameof(Sale), sale.Id);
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
        CancellationToken cancellationToken = default,
        bool actorIsAdmin = true)
    {
        // The treasury lock is transaction-owned (owner, 21 Dec 2026): it is taken inside this operation's own
        // transaction and released by the COMMIT or the ROLLBACK at the end of it, never by a hand release. A call made
        // from inside another money operation joins that operation's transaction and commits nothing of its own.
        var ownsTransaction = !_tx.IsOpen;
        if (ownsTransaction)
            await _tx.BeginAsync(cancellationToken);
        try
        {
            var gate = await _gate.EnterAsync(StockWriteKind.Movement, cancellationToken);
            if (!gate.Acquired)
                return Result<SaleDto>.Failure(gate.Error!);

            // A refund with no shift open is paid out of the treasury pool, so the whole refund is one money operation: the
            // one pool lock is taken before the pool is read and released when the refund is committed. A refusal rolls
            // back and leaves the lock free.
            await using var poolLock = await GHOST.Application.Cash.TreasuryPoolGuard.AcquireAsync(_shifts as GHOST.Application.Cash.ITreasuryPoolGuardHost, cancellationToken);
            if (!poolLock.Acquired)
                return Result<SaleDto>.Failure(GHOST.Application.Cash.TreasuryPoolGuard.BusyMessage);

            var result = await RefundCoreAsync(saleId, adminUserId, reason, returnToStock, cashShiftId, actorIsAdmin, cancellationToken);
            if (result.IsSuccess)
            {
                if (ownsTransaction)
                    await _tx.CommitAsync(cancellationToken);
            }
            else
                if (_rejections is not null) await _rejections.RejectedAsync(adminUserId, "Sale.RefundRejected", "Sale", saleId, result.Error, cancellationToken);
            return result;
        }
        finally
        {
            if (ownsTransaction)
                await _tx.RollbackAsync();
        }
    }

    private async Task<Result<SaleDto>> RefundCoreAsync(
        Guid saleId,
        Guid adminUserId,
        string reason,
        bool returnToStock,
        Guid? requestedShiftId,
        bool actorIsAdmin,
        CancellationToken cancellationToken)
    {
        var sale = await _sales.GetAsync(saleId, cancellationToken);
        if (sale is null)
            return Result<SaleDto>.Failure("Invoice was not found.");

        // His rule (3 Dec 2026, 22:13): a refund is for products only, within five minutes of the sale, and that holds for
        // every role including the Admin. Play time is never refundable, so an invoice carrying it cannot be refunded.
        if (sale.Items.Any(i => i.ItemType.ToString() != nameof(SaleItemType.Product)))
            return Result<SaleDto>.Failure("Only product invoices can be refunded. Play time is not refundable.");
        if (GhostClock.UtcNow - (sale.PaidAt ?? sale.CreatedAt) > Sale.RefundWindow)
            return Result<SaleDto>.Failure("The 5 minute refund window has passed. Ask the Admin to handle it as a manual correction.");

        // The server decides where the cash comes from: the shift that is open right now, whoever owns it (the venue
        // has one till and one open shift). The Admin is recorded as the approver. A shift id sent by the client is
        // only a check; it can never choose a different shift.
        var openShifts = await _shifts.GetOpenShiftsWithCashAsync(cancellationToken);
        if (openShifts.Count > 1)
        {
            // Unexpected state: never guess which shift the cash should leave from.
            if (_rejections is not null) await _rejections.RejectedAsync(adminUserId, "Sale.RefundRejected", "Sale", saleId, "More than one open shift.", cancellationToken);
            return Result<SaleDto>.Failure("More than one shift is open. Close the extra shift before refunding.");
        }

        Shift? shift = openShifts.Count == 1 ? openShifts[0] : null;
        if (shift is not null && requestedShiftId is { } requested && requested != shift.Id)
            return Result<SaleDto>.Failure("That shift is not allowed for this refund. Refunds post to the shift that is open now.");

        // A cashier takes back only an immediate mistake: the rules are checked here, before anything changes.
        // Stock always goes back (the goods were never used); the cashier cannot choose otherwise.
        if (!actorIsAdmin)
        {
            if (shift is null)
                return Result<SaleDto>.Failure("A cashier's refund needs their open shift. Ask the Admin to refund it.");
            try { sale.EnsureStaffRefundAllowed(adminUserId, shift, GhostClock.UtcNow); }
            catch (BusinessRuleValidationException exception) { return Result<SaleDto>.Failure(exception.Message); }
            returnToStock = true;
        }

        // With no shift open the money still has to come from somewhere the venue really holds: the treasury (owner,
        // 11 Dec 2026). It leaves as a treasury cash-in with the reason "مرتجع", so a refund no longer waits for a shift.
        GHOST.Domain.Entities.TreasuryCashIn? treasuryCashIn = null;
        if (shift is null && sale.PaidTotal > 0)
        {
            if (_treasury is null)
                return Result<SaleDto>.Failure("A refund needs an open shift. Open a shift first.");

            var closed = await _treasury.GetLatestClosedShiftCashAsync(cancellationToken);
            var balances = await _treasury.GetCashInBalancesAsync(cancellationToken);
            var pool = GHOST.Application.Cash.TreasuryPoolCalculator.Compute(Array.Empty<Shift>(), closed, balances);
            if (sale.PaidTotal > pool.PoolTotal)
                return Result<SaleDto>.Failure("The treasury does not hold enough cash for this refund. Open a shift first.");

            try
            {
                treasuryCashIn = GHOST.Domain.Entities.TreasuryCashIn.Create(
                    sale.PaidTotal,
                    GHOST.Domain.Entities.TreasuryCashPurpose.Refund,
                    adminUserId,
                    sourceType: nameof(Sale),
                    sourceId: sale.Id,
                    idempotencyKey: $"refund:{sale.Id}");
            }
            catch (BusinessRuleValidationException exception)
            {
                return Result<SaleDto>.Failure(exception.Message);
            }

            await _treasury.AddCashInAsync(treasuryCashIn, cancellationToken);
        }

        var ids = sale.Items.Where(i => i.ProductId is not null).Select(i => i.ProductId!.Value).Distinct().ToList();
        var products = (await _products.GetManyAsync(ids, cancellationToken)).ToDictionary(p => p.Id);
        // A drink prepared from a recipe is a made item: a refund never puts the drink itself back into stock, because
        // its own stock row was never a real balance (the ingredients are what left the shelf).
        var madeProductIds = _catalog is null
            ? new HashSet<Guid>()
            : (await _catalog.GetRecipesAsync(ids, cancellationToken)).Select(r => r.ProductId).ToHashSet();

        try
        {
            sale.RefundAll(adminUserId, reason, returnToStock, shift, products, madeProductIds, treasuryCashIn?.Id);

            _audit.Record(
                adminUserId,
                actorIsAdmin ? "Sale.Refunded" : "Sale.RefundedByStaff",
                "Sale",
                sale.Id.ToString(),
                JsonSerializer.Serialize(new { sale.InvoiceNumber, amount = sale.PaidTotal, returnToStock, reason, cashShiftId = shift?.Id, treasuryCashInId = treasuryCashIn?.Id }));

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
        s.Refunds.Sum(r => r.Amount),
        s.IsSpecialPrice,
        s.CustomerId);
}
