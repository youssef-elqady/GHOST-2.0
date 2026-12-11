using GHOST.Domain.Entities;

namespace GHOST.Application.Payables;

/// <summary>Reads and appends the payables owed to the admin and the repayments made against them.</summary>
public interface IAdminPayableStore
{
    Task AddAsync(AdminPayable payable, CancellationToken cancellationToken = default);

    Task<AdminPayable?> GetAsync(Guid payableId, CancellationToken cancellationToken = default);

    /// <summary>The payable written for this expense, so a reversal finds what the venue still owes for it.</summary>
    Task<AdminPayable?> ForExpenseAsync(Guid expenseEntryId, CancellationToken cancellationToken = default);

    /// <summary>The repayment already recorded under this key, so a retry returns the first one instead of paying twice.</summary>
    Task<AdminPayableSettlement?> SettlementByKeyAsync(string idempotencyKey, CancellationToken cancellationToken = default);

    /// <summary>True when the expense behind this payable was reversed, which cancels what the venue owes for it.</summary>
    Task<bool> ExpenseReversedAsync(Guid expenseEntryId, CancellationToken cancellationToken = default);
}
