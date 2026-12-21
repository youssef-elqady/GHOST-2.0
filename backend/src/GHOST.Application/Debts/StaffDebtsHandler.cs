using System.Text.Json;
using GHOST.Application.Abstractions.Auditing;
using GHOST.Application.Abstractions.Persistence;
using GHOST.Application.Common.Exceptions;
using GHOST.Application.Common.Result;
using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Domain.Exceptions;

namespace GHOST.Application.Debts;

/// <summary>What staff may see of a debt: who and how much is left. Nothing else.</summary>
public sealed record StaffDebtDto(Guid CustomerId, string CustomerName, decimal Remaining);

public sealed record StaffDebtList(IReadOnlyList<StaffDebtDto> Items);

public sealed record RecordStaffDebtPaymentCommand(Guid CustomerId, decimal Amount, Guid StaffUserId, string? Note, string? IdempotencyKey);

public interface IStaffDebtStore
{
    /// <summary>
    /// The people whose name holds this text and who still owe something, with the whole remaining over their unrefunded
    /// invoices - and nobody else. The people who owe are decided before the limit is applied, so a settled customer never
    /// takes a slot from a debtor. An empty name, or one made only of the marks folding drops, returns nothing: the register of
    /// everyone who owes is the Admin's, not a cashier's read.
    /// </summary>
    Task<IReadOnlyList<StaffDebtDto>> ListOpenAsync(string? search, int take = StaffDebtsHandler.MaxNameMatches + 1,
        CancellationToken cancellationToken = default);
    Task<StaffDebtDto?> GetOpenAsync(Guid customerId, CancellationToken cancellationToken = default);
    /// <summary>The customer's invoices that still owe money, oldest first, tracked for update.</summary>
    Task<IReadOnlyList<Sale>> OpenSalesOldestFirstAsync(Guid customerId, CancellationToken cancellationToken = default);
    Task<Customer?> GetCustomerAsync(Guid customerId, CancellationToken cancellationToken = default);
    Task<DebtPayment?> GetPaymentByKeyAsync(Guid userId, string key, CancellationToken cancellationToken = default);
    Task AddPaymentAsync(DebtPayment payment, CancellationToken cancellationToken = default);
}

/// <summary>
/// Staff view and settlement of debts per person. A payment goes into the staff member's own open shift drawer once, and is
/// applied to that customer's oldest open invoices first. It can never exceed what the customer owes. Never edited or deleted.
/// </summary>
public sealed class StaffDebtsHandler
{
    // Each invoice gets its own DebtPayment row keyed "{key}:{n}" so the key length rule still holds.
    public const int MaxClientKeyLength = 56;

    /// <summary>
    /// How many people one search may answer with. Past this the answer is refused and asks for the full name, rather than
    /// dropping the people who came after the cut.
    /// </summary>
    public const int MaxNameMatches = 50;

    /// <summary>
    /// The characters a LIKE pattern reads as instructions rather than as text. Nobody is called one, and left in the search
    /// they turn a name into "every name with two words" - the register again, through a different door.
    /// </summary>
    public static ReadOnlySpan<char> Wildcards => "%_[";

    private readonly IStaffDebtStore _debts;
    private readonly IShiftRepository _shifts;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IAuditTrail _audit;

    public StaffDebtsHandler(IStaffDebtStore debts, IShiftRepository shifts, IUnitOfWork unitOfWork, IAuditTrail audit)
    {
        _debts = debts;
        _shifts = shifts;
        _unitOfWork = unitOfWork;
        _audit = audit;
    }

    /// <summary>
    /// A cashier asks about a person, never about the register (owner, 4 Dec 2026: "staff search a person's name and see
    /// only how much he owes - no register, no list of all debtors"). With no name there is nothing to answer. One row past
    /// the cap is returned so the caller can tell a full answer from a cut one (owner, 20 Dec 2026).
    /// </summary>
    public async Task<StaffDebtList> ListAsync(string? search, CancellationToken cancellationToken = default)
        => new(await _debts.ListOpenAsync(search, MaxNameMatches + 1, cancellationToken));

    /// <summary>
    /// One person's open debt, read by the id the cashier picked from the names the search answered with. Null when that
    /// person has nothing left to pay, which is not an error but the same answer as a settled customer anywhere else.
    /// </summary>
    public Task<StaffDebtDto?> GetAsync(Guid customerId, CancellationToken cancellationToken = default)
        => _debts.GetOpenAsync(customerId, cancellationToken);

    public async Task<Result<StaffDebtDto>> RecordPaymentAsync(RecordStaffDebtPaymentCommand command, CancellationToken cancellationToken = default)
    {
        if (command.StaffUserId == Guid.Empty)
            return Result<StaffDebtDto>.Failure("The acting user is required.");
        if (command.Amount <= 0 || decimal.Round(command.Amount, 2) != command.Amount)
            return Result<StaffDebtDto>.Failure("The amount must be greater than zero with at most two decimal places.");
        var key = string.IsNullOrWhiteSpace(command.IdempotencyKey) ? null : command.IdempotencyKey.Trim();
        if (key is { Length: > MaxClientKeyLength })
            return Result<StaffDebtDto>.Failure($"The idempotency key cannot exceed {MaxClientKeyLength} characters.");

        var customer = await _debts.GetCustomerAsync(command.CustomerId, cancellationToken);
        if (customer is null)
            return Result<StaffDebtDto>.Failure("Customer was not found.");

        if (key is not null && await _debts.GetPaymentByKeyAsync(command.StaffUserId, $"{key}:0", cancellationToken) is { } already)
        {
            // The same tap sent twice: answer with the customer's debt as it is now and change nothing.
            _ = already;
            return await CurrentAsync(customer, cancellationToken);
        }

        var open = await _debts.OpenSalesOldestFirstAsync(command.CustomerId, cancellationToken);
        var totalRemaining = open.Sum(s => s.DebtRemaining);
        if (totalRemaining <= 0)
            return Result<StaffDebtDto>.Failure("This customer has no debt.");
        if (command.Amount > totalRemaining)
            return Result<StaffDebtDto>.Failure($"The payment is more than what the customer owes ({totalRemaining:N2}).");

        var mine = await _shifts.GetOpenShiftsForUserWithCashAsync(command.StaffUserId, cancellationToken);
        if (mine.Count != 1)
            return Result<StaffDebtDto>.Failure("A debt payment goes into your drawer and needs exactly one open shift of yours. Open your shift first.");
        var shift = mine[0];

        try
        {
            var movementSourceId = Guid.NewGuid();
            var movement = shift.RecordCash(
                CashTransactionType.DebtPayment,
                CashDirection.In,
                command.Amount,
                command.StaffUserId,
                reason: $"سداد دين {customer.Name}",
                category: "Debt",
                sourceType: nameof(DebtPayment),
                sourceId: movementSourceId,
                idempotencyKey: $"staff-debt-payment:{movementSourceId}");

            var left = command.Amount;
            var n = 0;
            var allocations = new List<object>();
            foreach (var sale in open)
            {
                if (left <= 0) break;
                var part = Math.Min(left, sale.DebtRemaining);
                if (part <= 0) continue;
                sale.ApplyDebtPayment(part);
                var payment = DebtPayment.Record(sale.Id, part, shift.Id, movement.Id, command.StaffUserId, command.Note, key is null ? null : $"{key}:{n}");
                await _debts.AddPaymentAsync(payment, cancellationToken);
                allocations.Add(new { sale.InvoiceNumber, amount = part });
                left -= part;
                n++;
            }
            if (left != 0)
                return Result<StaffDebtDto>.Failure("The payment could not be fully applied. Nothing was saved.");

            _audit.Record(command.StaffUserId, "Debt.StaffPaymentRecorded", "Customer", customer.Id.ToString(),
                JsonSerializer.Serialize(new { customer = customer.Name, amount = command.Amount, shiftId = shift.Id, allocations }));
            await _unitOfWork.SaveChangesAsync(cancellationToken);
        }
        catch (BusinessRuleValidationException ex)
        {
            return Result<StaffDebtDto>.Failure(ex.Message);
        }
        catch (PersistenceConflictException)
        {
            return Result<StaffDebtDto>.Failure("This payment conflicts with an existing record. Refresh the list and try again.");
        }
        return await CurrentAsync(customer, cancellationToken);
    }

    private async Task<Result<StaffDebtDto>> CurrentAsync(Customer customer, CancellationToken cancellationToken)
    {
        // A fully paid customer is hidden from staff, so the answer then is a zero row, not "not found".
        var row = await _debts.GetOpenAsync(customer.Id, cancellationToken);
        return Result<StaffDebtDto>.Success(row ?? new StaffDebtDto(customer.Id, customer.Name, 0m));
    }
}
