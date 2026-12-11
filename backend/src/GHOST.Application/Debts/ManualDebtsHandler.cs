using System.Text.Json;
using GHOST.Application.Abstractions.Auditing;
using GHOST.Application.Abstractions.Persistence;
using GHOST.Application.Common.Exceptions;
using GHOST.Application.Common.Result;
using GHOST.Application.Customers;
using GHOST.Application.Workers;
using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Domain.Exceptions;

using GHOST.Domain.Common;

namespace GHOST.Application.Debts;

public interface IManualDebtStore
{
    Task<ManualDebt?> GetAsync(Guid id, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<ManualDebt>> ListAsync(bool includeHidden, CancellationToken cancellationToken = default);
    Task AddAsync(ManualDebt debt, CancellationToken cancellationToken = default);
    Task<ManualDebt?> FindByKeyAsync(string key, CancellationToken cancellationToken = default);
    Task<ManualDebtSettlement?> FindSettlementByKeyAsync(string key, CancellationToken cancellationToken = default);

    /// <summary>Every debt recorded on one person, newest first, for the by-name screen (owner, 11 Dec 2026).</summary>
    Task<IReadOnlyList<ManualDebt>> ListForPersonAsync(Guid customerId, CancellationToken cancellationToken = default);

    /// <summary>What was taken on each of these debts: the goods, with the shift they left on.</summary>
    Task<IReadOnlyList<StaffConsumption>> ListConsumptionsAsync(IReadOnlyCollection<Guid> debtIds, CancellationToken cancellationToken = default);

    /// <summary>The drawer movements that paid for these debts, so a cash take shows the shift it left on.</summary>
    Task<IReadOnlyList<CashTransaction>> ListCashMovementsAsync(IReadOnlyCollection<Guid> debtIds, CancellationToken cancellationToken = default);
}

public sealed record RecordManualDebtCommand(string DebtorName, Guid? CustomerId, Guid? WorkerId, decimal Amount, string? Reason, Guid ActorUserId, string? IdempotencyKey);
public sealed record SettleManualDebtCommand(Guid DebtId, decimal Amount, Guid ActorUserId, string? Note, string? IdempotencyKey);
public sealed record ManualDebtSnapshot(Guid Id, string DebtorName, decimal Amount, decimal SettledAmount, decimal Remaining, string Status);

/// <summary>One thing a named person took, as the by-name screen shows it.</summary>
public sealed record PersonTakeLine(
    Guid DebtId,
    string Reason,
    decimal Amount,
    decimal Paid,
    decimal Remaining,
    DateTimeOffset TakenAt,
    string Status,
    Guid? ShiftId,
    IReadOnlyList<string> Items);

public sealed record PersonTakesDetail(
    Guid CustomerId,
    string Name,
    decimal Total,
    decimal Paid,
    decimal Remaining,
    IReadOnlyList<PersonTakeLine> Lines);

/// <summary>
/// Debts on any person, recorded by the Admin. Recording moves no cash. Settlement is money IN to the
/// single open drawer, never above the remaining. No edit, no delete: reversal (before any settlement)
/// or hide.
/// </summary>
public sealed class ManualDebtsHandler
{
    private readonly IManualDebtStore _debts;
    private readonly IShiftRepository _shifts;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IAuditTrail _audit;
    private readonly ICustomerStore _customers;
    private readonly IWorkerStore _workers;
    private readonly GHOST.Application.Cash.ITreasuryRepository _treasury;
    private readonly IProductRepository? _products;

    public ManualDebtsHandler(
        IManualDebtStore debts,
        IShiftRepository shifts,
        IUnitOfWork unitOfWork,
        IAuditTrail audit,
        ICustomerStore customers,
        IWorkerStore workers,
        GHOST.Application.Cash.ITreasuryRepository treasury,
        IProductRepository? products = null)
    {
        _debts = debts;
        _shifts = shifts;
        _unitOfWork = unitOfWork;
        _audit = audit;
        _customers = customers;
        _workers = workers;
        _treasury = treasury;
        _products = products;
    }

    private static ManualDebtSnapshot Snapshot(ManualDebt d) =>
        new(d.Id, d.DebtorName, d.Amount, d.SettledAmount, d.Remaining, d.Status.ToString());

    /// <summary>
    /// The person a manual debt belongs to. A picked person is used as it stands, name included, so the debt cannot carry
    /// a second spelling of the same person. A name with no person behind it becomes one: an existing person with the same
    /// folded name is reused, otherwise a new person is added and audited as any other new person.
    /// A worker debt keeps the name the picker sent, because the worker's id is what its person key is built from.
    /// </summary>
    private async Task<Result<(Guid? CustomerId, string Name)>> ResolvePersonAsync(RecordManualDebtCommand command, CancellationToken cancellationToken)
    {
        if (command.CustomerId is not null && command.WorkerId is not null)
            return Result<(Guid?, string)>.Failure("A debt belongs to one person: a customer or a worker, not both.");

        if (command.CustomerId is { } customerId)
        {
            var person = await _customers.GetAsync(customerId, cancellationToken);
            return person is null
                ? Result<(Guid?, string)>.Failure("The person was not found.")
                : Result<(Guid?, string)>.Success((person.Id, person.Name));
        }

        if (command.WorkerId is { } workerId)
        {
            // Owner's review, 4 Dec 2026, P3: the debt belongs to the worker, so the name on it is the worker's own. A name
            // typed by the client is not evidence of anything and is never stored.
            var worker = await _workers.GetAsync(workerId, cancellationToken);
            return worker is null
                ? Result<(Guid?, string)>.Failure("The worker was not found.")
                : Result<(Guid?, string)>.Success((null, worker.Name));
        }

        var typed = command.DebtorName?.Trim() ?? string.Empty;
        if (typed.Length == 0)
            return Result<(Guid?, string)>.Failure("Choose the person this debt belongs to.");

        Customer candidate;
        try { candidate = Customer.Create(typed, null, command.ActorUserId); }
        catch (BusinessRuleValidationException exception) { return Result<(Guid?, string)>.Failure(exception.Message); }

        if (await _customers.FindByNormalizedNameAsync(candidate.NormalizedName, cancellationToken) is { } existing)
            return Result<(Guid?, string)>.Success((existing.Id, existing.Name));

        await _customers.AddAsync(candidate, cancellationToken);
        _audit.Record(command.ActorUserId, "Customer.Created", "Customer", candidate.Id.ToString(),
            JsonSerializer.Serialize(new { candidate.Name }));
        return Result<(Guid?, string)>.Success((candidate.Id, candidate.Name));
    }

    public async Task<Result<IReadOnlyList<ManualDebtSnapshot>>> ListAsync(bool includeHidden, CancellationToken cancellationToken = default)
        => Result<IReadOnlyList<ManualDebtSnapshot>>.Success(
            (await _debts.ListAsync(includeHidden, cancellationToken)).Select(Snapshot).ToArray());

    public async Task<Result<ManualDebtSnapshot>> RecordAsync(RecordManualDebtCommand command, CancellationToken cancellationToken = default)
    {
        var created = await CreateDebtAsync(command, cancellationToken);
        if (!created.IsSuccess)
            return Result<ManualDebtSnapshot>.Failure(created.Error);

        var key = string.IsNullOrWhiteSpace(command.IdempotencyKey) ? null : command.IdempotencyKey.Trim();
        try
        {
            await _unitOfWork.SaveChangesAsync(cancellationToken);
        }
        catch (PersistenceConflictException exception)
        {
            // Two identical entries at the same instant: the other one took the key, so this one answers with that debt.
            if (key is not null && await _debts.FindByKeyAsync(key, cancellationToken) is { } raced)
                return Result<ManualDebtSnapshot>.Success(Snapshot(raced));
            return Result<ManualDebtSnapshot>.Failure(exception.Message);
        }

        return Result<ManualDebtSnapshot>.Success(Snapshot(created.Value!));
    }

    /// <summary>
    /// Records the debt without saving, so a caller can write the money or the goods it is charged to in the same
    /// transaction (a child's take, 11 Dec 2026). The debt and what it paid for commit together or not at all.
    /// </summary>
    public async Task<Result<ManualDebt>> CreateDebtAsync(RecordManualDebtCommand command, CancellationToken cancellationToken = default)
    {
        // Owner (4 Dec 2026): a debt belongs to a person, never to a name typed into a box. The person is picked from the
        // people already on the system, and a name that is not there yet becomes a new person - once, because the same
        // folded name is the same person. The debt carries the person's id, which is what makes everything one person owes
        // add up on one row instead of splitting into a typed-name bucket beside their invoices.
        // Owner's review, 4 Dec 2026, P2: the key was carried and never read, so a double tap made two debts. The same key
        // finds the debt it already made and returns it, the way a settlement already does.
        var key = string.IsNullOrWhiteSpace(command.IdempotencyKey) ? null : command.IdempotencyKey.Trim();
        if (key is not null && await _debts.FindByKeyAsync(key, cancellationToken) is { } already)
        {
            // A key reused for a DIFFERENT debt is refused, not answered with the first one (backend review, 4 Dec 2026, P3).
            // The same way a worker withdrawal does it: 100 recorded, the same key with 500 is a mistake, not a replay.
            // The amount always has to match. The person is compared only when the caller named one explicitly: a typed name
            // is resolved to a person after this check, so a replay of the same command must not be refused for that.
            // Round 4, 4 Dec 2026: the reason and a typed name were not compared, so 100 "إيجار" and 100 "كهربا" with one key
            // replayed silently and the second debt was never recorded, and so did a debt for one typed name and another.
            // Both are part of what the debt is, so a key reused for either is refused like a different amount.
            var sameReason = string.Equals((already.Reason ?? string.Empty).Trim(), (command.Reason ?? string.Empty).Trim(), StringComparison.Ordinal);
            var sameTypedName = command.CustomerId is not null || command.WorkerId is not null
                || NameNormalizer.Fold(already.DebtorName) == NameNormalizer.Fold(command.DebtorName);
            if (already.Amount != command.Amount
                || !sameReason
                || !sameTypedName
                || (command.CustomerId is { } customer && already.CustomerId != customer)
                || (command.WorkerId is { } worker && already.WorkerId != worker))
                return Result<ManualDebt>.Failure("The idempotency key is already used for a different debt. Refresh and record this debt as a new one.");
            return Result<ManualDebt>.Success(already);
        }

        var person = await ResolvePersonAsync(command, cancellationToken);
        if (!person.IsSuccess)
            return Result<ManualDebt>.Failure(person.Error);

        try
        {
            var debt = ManualDebt.Create(person.Value!.Name, person.Value.CustomerId, command.WorkerId, command.Amount, command.Reason ?? string.Empty, command.ActorUserId, key);
            await _debts.AddAsync(debt, cancellationToken);
            _audit.Record(command.ActorUserId, "ManualDebt.Recorded", "ManualDebt", debt.Id.ToString(),
                JsonSerializer.Serialize(new { debt.DebtorName, debt.Amount, debt.Reason, debt.CustomerId, debt.WorkerId }));
            return Result<ManualDebt>.Success(debt);
        }
        catch (BusinessRuleValidationException exception)
        {
            return Result<ManualDebt>.Failure(exception.Message);
        }
    }

    public async Task<Result<ManualDebtSnapshot>> SettleAsync(SettleManualDebtCommand command, CancellationToken cancellationToken = default)
    {
        if (command.ActorUserId == Guid.Empty)
            return Result<ManualDebtSnapshot>.Failure("The acting user is required.");

        var debt = await _debts.GetAsync(command.DebtId, cancellationToken);
        if (debt is null)
            return Result<ManualDebtSnapshot>.Failure("The debt was not found.");

        var key = string.IsNullOrWhiteSpace(command.IdempotencyKey) ? null : command.IdempotencyKey.Trim();
        if (key is not null && await _debts.FindSettlementByKeyAsync(key, cancellationToken) is { } existing)
        {
            if (existing.DebtId != debt.Id || existing.Amount != command.Amount)
                return Result<ManualDebtSnapshot>.Failure("This idempotency key was already used for a different cash movement.");
            return Result<ManualDebtSnapshot>.Success(Snapshot(debt));
        }

        var open = await _shifts.GetOpenShiftsWithCashAsync(cancellationToken);
        if (open.Count > 1)
            return Result<ManualDebtSnapshot>.Failure("More than one shift is open. Close the extra shift first.");

        try
        {
            if (open.Count == 1)
            {
                var shift = open[0];
                var settlement = debt.Settle(command.Amount, shift.Id, command.ActorUserId, command.Note, key);
                shift.RecordCash(
                    CashTransactionType.DebtPayment, CashDirection.In, command.Amount, command.ActorUserId,
                    reason: $"سداد دين {debt.DebtorName}", category: "Debt",
                    sourceType: nameof(ManualDebtSettlement), sourceId: settlement.Id,
                    idempotencyKey: key is null ? null : $"manual-debt:{key}");
            }
            else
            {
                // No shift open: the money comes into the treasury instead of a drawer, with the reason "تحصيل دين"
                // (owner, 11 Dec 2026). This is how the father settles what his children took after hours.
                var cashIn = GHOST.Domain.Entities.TreasuryCashIn.Create(
                    command.Amount,
                    GHOST.Domain.Entities.TreasuryCashPurpose.DebtCollection,
                    command.ActorUserId,
                    sourceType: nameof(ManualDebt),
                    sourceId: debt.Id,
                    idempotencyKey: key is null ? null : $"debt:{key}");
                await _treasury.AddCashInAsync(cashIn, cancellationToken);
                debt.SettleFromTreasury(command.Amount, cashIn.Id, command.ActorUserId, command.Note, key);
            }

            _audit.Record(command.ActorUserId, "ManualDebt.Settled", "ManualDebt", debt.Id.ToString(),
                JsonSerializer.Serialize(new { debt.DebtorName, amount = command.Amount, remaining = debt.Remaining }));
            await _unitOfWork.SaveChangesAsync(cancellationToken);
            return Result<ManualDebtSnapshot>.Success(Snapshot(debt));
        }
        catch (BusinessRuleValidationException exception)
        {
            return Result<ManualDebtSnapshot>.Failure(exception.Message);
        }
        catch (PersistenceConflictException exception)
        {
            return Result<ManualDebtSnapshot>.Failure(exception.Message);
        }
    }

    public async Task<Result<ManualDebtSnapshot>> ReverseAsync(Guid debtId, Guid actorId, string? reason, CancellationToken cancellationToken = default)
    {
        var debt = await _debts.GetAsync(debtId, cancellationToken);
        if (debt is null)
            return Result<ManualDebtSnapshot>.Failure("The debt was not found.");
        try
        {
            debt.Reverse(reason ?? string.Empty, actorId);
            _audit.Record(actorId, "ManualDebt.Reversed", "ManualDebt", debt.Id.ToString(),
                JsonSerializer.Serialize(new { debt.DebtorName, reason }));
            await _unitOfWork.SaveChangesAsync(cancellationToken);
            return Result<ManualDebtSnapshot>.Success(Snapshot(debt));
        }
        catch (BusinessRuleValidationException exception)
        {
            return Result<ManualDebtSnapshot>.Failure(exception.Message);
        }
        catch (PersistenceConflictException exception)
        {
            return Result<ManualDebtSnapshot>.Failure(exception.Message);
        }
    }

    /// <summary>
    /// Everything one named person took, in one screen: each line with what it was, the day and the shift, what it cost,
    /// and what was paid (owner, 11 Dec 2026 - his children are not staff, so their record is a debt, not a salary).
    /// </summary>
    public async Task<Result<PersonTakesDetail>> GetPersonDetailAsync(Guid customerId, CancellationToken cancellationToken = default)
    {
        if (customerId == Guid.Empty)
            return Result<PersonTakesDetail>.Failure("The person is required.");

        var person = await _customers.GetAsync(customerId, cancellationToken);
        if (person is null)
            return Result<PersonTakesDetail>.Failure("The person was not found.");

        var debts = await _debts.ListForPersonAsync(customerId, cancellationToken);
        var debtIds = debts.Select(d => d.Id).ToList();
        var consumptions = debtIds.Count == 0
            ? Array.Empty<StaffConsumption>()
            : (await _debts.ListConsumptionsAsync(debtIds, cancellationToken)).ToArray();
        var cash = debtIds.Count == 0
            ? Array.Empty<CashTransaction>()
            : (await _debts.ListCashMovementsAsync(debtIds, cancellationToken)).ToArray();
        // The goods line has to name what was taken, not the product's id: the Admin reads this screen (11 Dec 2026).
        var takenIds = consumptions.Select(c => c.ProductId).Distinct().ToList();
        var productNames = _products is null || takenIds.Count == 0
            ? new Dictionary<Guid, string>()
            : (await _products.GetManyAsync(takenIds, cancellationToken)).ToDictionary(p => p.Id, p => p.Name);

        string NameOf(Guid productId) => productNames.TryGetValue(productId, out var name) ? name : "صنف محذوف";

        var lines = debts.Select(debt =>
        {
            var goods = consumptions.Where(c => c.ManualDebtId == debt.Id).ToList();
            var shiftId = goods.Select(g => g.ShiftId).FirstOrDefault(id => id is not null)
                          ?? cash.FirstOrDefault(c => c.SourceId == debt.Id)?.ShiftId;
            var items = goods
                .Select(g => $"{NameOf(g.ProductId)} × {g.Quantity:N0} = {g.Amount:N2}")
                .ToList();
            return new PersonTakeLine(
                debt.Id,
                debt.Reason,
                debt.Amount,
                debt.SettledAmount,
                debt.Remaining,
                debt.CreatedAt,
                debt.Status.ToString(),
                shiftId,
                items);
        }).ToList();

        var total = debts.Sum(d => d.Amount);
        var paid = debts.Sum(d => d.SettledAmount);
        return Result<PersonTakesDetail>.Success(new PersonTakesDetail(person.Id, person.Name, total, paid, total - paid, lines));
    }

    public async Task<Result<ManualDebtSnapshot>> HideAsync(Guid debtId, Guid actorId, CancellationToken cancellationToken = default)
    {
        var debt = await _debts.GetAsync(debtId, cancellationToken);
        if (debt is null)
            return Result<ManualDebtSnapshot>.Failure("The debt was not found.");
        try
        {
            debt.Hide(actorId);
            _audit.Record(actorId, "ManualDebt.Hidden", "ManualDebt", debt.Id.ToString(),
                JsonSerializer.Serialize(new { debt.DebtorName }));
            await _unitOfWork.SaveChangesAsync(cancellationToken);
            return Result<ManualDebtSnapshot>.Success(Snapshot(debt));
        }
        catch (BusinessRuleValidationException exception)
        {
            return Result<ManualDebtSnapshot>.Failure(exception.Message);
        }
        catch (PersistenceConflictException exception)
        {
            return Result<ManualDebtSnapshot>.Failure(exception.Message);
        }
    }
}
