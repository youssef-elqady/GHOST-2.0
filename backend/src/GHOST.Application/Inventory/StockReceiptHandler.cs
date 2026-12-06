using System.Text.Json;
using GHOST.Application.Abstractions.Auditing;
using GHOST.Application.Abstractions.Persistence;
using GHOST.Application.Catalog;
using GHOST.Application.Common.Exceptions;
using GHOST.Application.Common.Result;
using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Domain.Exceptions;

namespace GHOST.Application.Inventory;

/// <summary>
/// One received line. Three ways to say it, all landing on the same stock number:
/// base quantity and unit cost (Quantity + UnitCost), a number of packs and the cost of one pack (Packs + PackCost),
/// or the net usable quantity and what was paid in total (Quantity + TotalCost, for loose items weighed after peeling).
/// </summary>
public sealed record ReceiptLineInput(Guid ProductId, decimal Quantity, decimal UnitCost, DateOnly? ExpiryDate,
    decimal? Packs = null, decimal? PackCost = null, decimal? TotalCost = null);

public sealed record CreateReceiptCommand(
    Guid ShiftId,
    Guid ActorUserId,
    string? SupplierName,
    IReadOnlyList<ReceiptLineInput> Lines,
    string? InvoiceReference = null,
    string? Notes = null,
    string? IdempotencyKey = null,
    bool OnCredit = false,
    bool IsOpening = false);

public sealed record RejectReceiptCommand(
    Guid ReceiptId,
    Guid AdminUserId,
    string Reason,
    ReceiptRejectionOutcome Outcome,
    Guid? CashReturnShiftId);

public sealed record ReceiptItemDto(Guid ProductId, decimal Quantity, decimal UnitCost, decimal LineTotal, DateOnly? ExpiryDate);

public sealed record ReceiptDto(
    Guid Id,
    Guid ShiftId,
    Guid CreatedById,
    string? SupplierName,
    string? InvoiceReference,
    string? Notes,
    string Status,
    decimal TotalCost,
    string? RejectionReason,
    string? RejectionOutcome,
    DateTimeOffset CreatedAt,
    IReadOnlyList<ReceiptItemDto> Items,
    string PaymentTerms = "PaidInCash");

/// <summary>Stock receipt workflow (SRS FR-34, FR-35).</summary>
public sealed class StockReceiptHandler
{
    private readonly IStockReceiptRepository _receipts;
    private readonly IProductRepository _products;
    private readonly IShiftRepository _shifts;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IAuditTrail _audit;
    private readonly IStocktakeOpenGuard? _stocktake;
    private readonly IWriteTransaction _tx;
    private readonly ICatalogStore? _catalog;

    public StockReceiptHandler(
        IStockReceiptRepository receipts,
        IProductRepository products,
        IShiftRepository shifts,
        IUnitOfWork unitOfWork,
        IAuditTrail audit,
        IWriteTransaction? writeTransaction = null,
        ICatalogStore? catalog = null,
        IStocktakeOpenGuard? stocktakeGuard = null)
    {
        _stocktake = stocktakeGuard;
        _catalog = catalog;
        _tx = writeTransaction ?? NoWriteTransaction.Instance;
        _receipts = receipts;
        _products = products;
        _shifts = shifts;
        _unitOfWork = unitOfWork;
        _audit = audit;
    }

    /// <summary>
    /// Turns the way the person counted the delivery into the base quantity and the cost of one base unit. The cost per
    /// base unit is the line total divided by the converted quantity, once, so a carton or a peeled weight never rounds twice.
    /// </summary>
    public static (decimal Quantity, decimal UnitCost) ResolveLine(ReceiptLineInput line, Product product)
    {
        if (line.Packs is { } packs)
        {
            if (product.PackSize is not { } packSize || packSize <= 0)
                throw new BusinessRuleValidationException($"'{product.Name}' has no pack size, so it cannot be received by the pack. Set its pack size first, or receive it in {product.Unit}.");
            if (packs <= 0 || decimal.Round(packs, 3) != packs)
                throw new BusinessRuleValidationException("The number of packs must be above zero with at most three decimals.");
            var packCost = line.PackCost ?? 0m;
            if (packCost < 0) throw new BusinessRuleValidationException("The pack cost cannot be negative.");
            var converted = packs * packSize;
            if (decimal.Round(converted, 3) != converted)
                throw new BusinessRuleValidationException("The converted quantity must have at most three decimals.");
            var total = packs * packCost;
            return (converted, decimal.Round(total / converted, 4, MidpointRounding.AwayFromZero));
        }
        if (line.TotalCost is { } paid)
        {
            if (line.Quantity <= 0) throw new BusinessRuleValidationException("Quantity must be greater than zero.");
            if (paid < 0) throw new BusinessRuleValidationException("The total paid cannot be negative.");
            return (line.Quantity, decimal.Round(paid / line.Quantity, 4, MidpointRounding.AwayFromZero));
        }
        return (line.Quantity, line.UnitCost);
    }

    private static string? CleanKey(string? key) => string.IsNullOrWhiteSpace(key) ? null : key.Trim();

    /// <summary>Canonical hash of the request content. Order of lines does not matter.</summary>
    public static string Fingerprint(CreateReceiptCommand command)
    {
        static string Clean(string? s) => string.IsNullOrWhiteSpace(s) ? string.Empty : s.Trim();
        var lines = string.Join(";", command.Lines
            .OrderBy(l => l.ProductId).ThenBy(l => l.Quantity).ThenBy(l => l.UnitCost)
            .Select(l => FormattableString.Invariant($"{l.ProductId:N}x{l.Quantity:0.####}@{l.UnitCost:0.####}#{l.ExpiryDate:yyyy-MM-dd}")));
        var raw = FormattableString.Invariant(
            $"{command.ShiftId:N}|{Clean(command.SupplierName)}|{Clean(command.InvoiceReference)}|{Clean(command.Notes)}|{lines}");
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(raw)));
    }

    private static bool SameReceipt(StockReceipt existing, CreateReceiptCommand command)
        => existing.CreatedById == command.ActorUserId
           && existing.ShiftId == command.ShiftId
           && existing.RequestFingerprint is not null
           && existing.RequestFingerprint == Fingerprint(command);

    public async Task<Result<ReceiptDto>> CreateAsync(
        CreateReceiptCommand command,
        CancellationToken cancellationToken = default)
    {
        if (_stocktake is not null && await _stocktake.IsAnyOpenAsync(cancellationToken))
            return Result<ReceiptDto>.Failure(IStocktakeOpenGuard.Message);
        // An opening balance records goods that were already on the shelf: it is neither cash nor credit.
        if (command.IsOpening && command.OnCredit)
            return Result<ReceiptDto>.Failure("An opening balance is neither cash nor credit.");

        // One explicit transaction. Lock order (docs/design/DEADLOCK-1205-DESIGN-AR.md): key, Shift, Products by Id.
        // A deadlock (1205) is retried by the caller around this WHOLE method.
        await _tx.BeginAsync(cancellationToken);
        try
        {
            return await CreateLockedAsync(command, cancellationToken);
        }
        finally
        {
            await _tx.RollbackAsync();
        }
    }

    private async Task<Result<ReceiptDto>> CreateLockedAsync(
        CreateReceiptCommand command,
        CancellationToken cancellationToken)
    {
        var key = CleanKey(command.IdempotencyKey);

        if (key is not null)
        {
            if (await _tx.AcquireKeyLockAsync(IdempotencyLockNames.StockReceipt(command.ActorUserId, key), cancellationToken) == KeyLockResult.TimedOut)
                return Result<ReceiptDto>.Failure("Another request with the same idempotency key is still running. Wait a moment and send the same request again with the same idempotency key.");

            // Same key again (retry after a timeout, double tap) returns the original receipt: no second stock increase, no second cash movement.
            // Checked AFTER the key lock, so a request that waited sees the committed receipt and writes nothing.
            var existing = await _receipts.GetByIdempotencyKeyAsync(command.ActorUserId, key, cancellationToken);
            if (existing is not null)
            {
                return SameReceipt(existing, command)
                    ? Result<ReceiptDto>.Success(ToDto(existing))
                    : Result<ReceiptDto>.Failure("This idempotency key was already used for a different receipt.");
            }
        }

        await _tx.LockShiftAsync(command.ShiftId, cancellationToken);
        var shift = await _shifts.GetWithCashAsync(command.ShiftId, cancellationToken);
        if (shift is null)
            return Result<ReceiptDto>.Failure("Shift was not found.");

        var ids = command.Lines.Select(l => l.ProductId).Distinct().ToList();
        await _tx.LockProductsAsync(ids, cancellationToken);
        var products = (await _products.GetManyAsync(ids, cancellationToken)).ToDictionary(p => p.Id);
        if (products.Count != ids.Count)
            return Result<ReceiptDto>.Failure("A product on the receipt was not found.");

        // A drink prepared from a recipe never arrives as stock: it is made in the shop from its ingredients, so receiving
        // it would create stock that does not exist (owner's question on the intake screen, 3 Dec 2026).
        if (_catalog is not null)
        {
            var recipes = await _catalog.GetRecipesAsync(ids, cancellationToken);
            var madeIds = recipes.Select(r => r.ProductId).Distinct().ToList();
            if (madeIds.Count > 0)
            {
                var made = madeIds.Select(id => products[id].Name).OrderBy(n => n, StringComparer.Ordinal).ToList();
                return Result<ReceiptDto>.Failure(
                    $"A made item cannot be received into stock: {string.Join("، ", made)} is prepared from its recipe. Receive its ingredients instead.");
            }
        }

        try
        {
            var lines = new List<StockReceipt.Line>(command.Lines.Count);
            foreach (var l in command.Lines)
            {
                var product = products[l.ProductId];
                var (quantity, unitCost) = ResolveLine(l, product);
                lines.Add(new StockReceipt.Line(product, quantity, unitCost, l.ExpiryDate));
            }

            var receipt = StockReceipt.Receive(shift, command.ActorUserId, command.SupplierName, lines,
                command.InvoiceReference, command.Notes, key, key is null ? null : Fingerprint(command),
                command.IsOpening ? GHOST.Domain.Enums.StockReceiptPaymentTerms.Opening
                    : command.OnCredit ? GHOST.Domain.Enums.StockReceiptPaymentTerms.OnCredit
                    : GHOST.Domain.Enums.StockReceiptPaymentTerms.PaidInCash);
            await _receipts.AddAsync(receipt, cancellationToken);

            _audit.Record(
                command.ActorUserId,
                "StockReceipt.Created",
                "StockReceipt",
                receipt.Id.ToString(),
                JsonSerializer.Serialize(new { receipt.TotalCost, items = receipt.Items.Count }));

            await _unitOfWork.SaveChangesAsync(cancellationToken);
            await _tx.CommitAsync(cancellationToken);
            return Result<ReceiptDto>.Success(ToDto(receipt));
        }
        catch (BusinessRuleValidationException exception)
        {
            return Result<ReceiptDto>.Failure(exception.Message);
        }
        catch (PersistenceConflictException exception)
        {
            // Two identical requests at the same instant: the other one won the unique index on the key.
            // Return its receipt instead of an error. This handler instance's DbContext still tracks the failed
            // changes, so the winner is read through a repository call that does not depend on them.
            if (key is not null)
            {
                var winner = await _receipts.GetByIdempotencyKeyAsync(command.ActorUserId, key, cancellationToken);
                if (winner is not null && SameReceipt(winner, command))
                    return Result<ReceiptDto>.Success(ToDto(winner));
            }

            return Result<ReceiptDto>.Failure(exception.Message);
        }
    }

    public async Task<Result<ReceiptDto>> ApproveAsync(
        Guid receiptId,
        Guid adminUserId,
        CancellationToken cancellationToken = default)
    {
        if (_stocktake is not null && await _stocktake.IsAnyOpenAsync(cancellationToken))
            return Result<ReceiptDto>.Failure(IStocktakeOpenGuard.Message);
        var receipt = await _receipts.GetAsync(receiptId, cancellationToken);
        if (receipt is null)
            return Result<ReceiptDto>.Failure("Receipt was not found.");

        try
        {
            receipt.Approve(adminUserId);
            _audit.Record(adminUserId, "StockReceipt.Approved", "StockReceipt", receipt.Id.ToString(), null);
            await _unitOfWork.SaveChangesAsync(cancellationToken);
            return Result<ReceiptDto>.Success(ToDto(receipt));
        }
        catch (BusinessRuleValidationException exception)
        {
            return Result<ReceiptDto>.Failure(exception.Message);
        }
        catch (PersistenceConflictException exception)
        {
            return Result<ReceiptDto>.Failure(exception.Message);
        }
    }

    public async Task<Result<ReceiptDto>> RejectAsync(
        RejectReceiptCommand command,
        CancellationToken cancellationToken = default)
    {
        if (_stocktake is not null && await _stocktake.IsAnyOpenAsync(cancellationToken))
            return Result<ReceiptDto>.Failure(IStocktakeOpenGuard.Message);
        var receipt = await _receipts.GetAsync(command.ReceiptId, cancellationToken);
        if (receipt is null)
            return Result<ReceiptDto>.Failure("Receipt was not found.");

        Shift? returnShift = null;
        if (command.Outcome == ReceiptRejectionOutcome.ReverseCash)
        {
            if (command.CashReturnShiftId is null)
                return Result<ReceiptDto>.Failure("Choose the open shift that receives the returned cash.");

            returnShift = await _shifts.GetWithCashAsync(command.CashReturnShiftId.Value, cancellationToken);
            if (returnShift is null)
                return Result<ReceiptDto>.Failure("Shift was not found.");
        }

        var ids = receipt.Items.Select(i => i.ProductId).Distinct().ToList();
        var products = (await _products.GetManyAsync(ids, cancellationToken)).ToDictionary(p => p.Id);

        try
        {
            receipt.Reject(command.AdminUserId, command.Reason, command.Outcome, products, returnShift);

            _audit.Record(
                command.AdminUserId,
                "StockReceipt.Rejected",
                "StockReceipt",
                receipt.Id.ToString(),
                JsonSerializer.Serialize(new
                {
                    outcome = command.Outcome.ToString(),
                    receipt.TotalCost,
                    receipt.RejectionReason,
                    chargedToStaffId = command.Outcome == ReceiptRejectionOutcome.ChargeToStaff
                        ? receipt.CreatedById
                        : (Guid?)null
                }));

            await _unitOfWork.SaveChangesAsync(cancellationToken);
            return Result<ReceiptDto>.Success(ToDto(receipt));
        }
        catch (BusinessRuleValidationException exception)
        {
            // Part of the goods was already sold, so the stock cannot be taken back out. Say that plainly.
            return Result<ReceiptDto>.Failure(
                exception.Message.StartsWith("Insufficient stock", StringComparison.Ordinal)
                    ? "Part of this receipt was already sold, so it cannot be rejected."
                    : exception.Message);
        }
        catch (PersistenceConflictException exception)
        {
            return Result<ReceiptDto>.Failure(exception.Message);
        }
    }

    public async Task<IReadOnlyList<ReceiptDto>> ListAsync(
        StockReceiptStatus? status,
        Guid? createdById,
        CancellationToken cancellationToken = default)
        => (await _receipts.ListAsync(status, createdById, cancellationToken)).Select(ToDto).ToList();

    private static ReceiptDto ToDto(StockReceipt r) => new(
        r.Id, r.ShiftId, r.CreatedById, r.SupplierName, r.InvoiceReference, r.Notes, r.Status.ToString(), r.TotalCost,
        r.RejectionReason, r.RejectionOutcome?.ToString(), r.CreatedAt,
        r.Items.Select(i => new ReceiptItemDto(i.ProductId, i.Quantity, i.UnitCost, i.LineTotal, i.ExpiryDate)).ToList(),
        r.PaymentTerms.ToString());
}
