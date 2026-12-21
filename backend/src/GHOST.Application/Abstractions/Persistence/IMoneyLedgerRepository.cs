using GHOST.Domain.Entities;
using GHOST.Domain.Enums;

namespace GHOST.Application.Abstractions.Persistence;

/// <summary>Reads and appends the money rows that are not tied to a single shift: supplier payments, expense entries and salary terms.</summary>
public interface IMoneyLedgerRepository
{
    /// <summary>True when at least one receipt carries this supplier's name, so a payment cannot land on a typo.</summary>
    Task<bool> SupplierHasReceiptsAsync(string supplierName, CancellationToken cancellationToken = default);

    /// <summary>What is still owed to a supplier: approved on-credit receipts minus net payments.</summary>
    Task<decimal> SupplierBalanceAsync(string supplierName, CancellationToken cancellationToken = default);

    Task AddPaymentAsync(SupplierPayment payment, CancellationToken cancellationToken = default);

    /// <summary>
    /// The state of the receipt a payment would settle, read inside the same lock the rejection takes (QA-AX03, owner
    /// 20 Dec 2026), or null when the receipt does not exist. It sits next to the payment rows on purpose: the guard that
    /// keeps a payment off a rejected receipt belongs with the payments that point at receipts.
    /// </summary>
    Task<StockReceiptStatus?> ReceiptStatusAsync(Guid receiptId, CancellationToken cancellationToken = default);

    Task<SupplierPayment?> GetPaymentAsync(Guid paymentId, CancellationToken cancellationToken = default);

    Task<bool> PaymentAlreadyReversedAsync(Guid paymentId, CancellationToken cancellationToken = default);

    Task AddExpenseAsync(ExpenseEntry entry, CancellationToken cancellationToken = default);

    Task<ExpenseEntry?> GetExpenseAsync(Guid expenseId, CancellationToken cancellationToken = default);

    /// <summary>The expense written for this cash movement, so a retry does not record it twice.</summary>
    Task<ExpenseEntry?> ExpenseForCashTransactionAsync(Guid cashTransactionId, CancellationToken cancellationToken = default)
        => Task.FromResult<ExpenseEntry?>(null);

    /// <summary>The expense this admin already recorded with this idempotency key, so a replayed request returns it.</summary>
    Task<ExpenseEntry?> ExpenseByIdempotencyKeyAsync(Guid createdById, string idempotencyKey, CancellationToken cancellationToken = default)
        => Task.FromResult<ExpenseEntry?>(null);

    Task<bool> ExpenseAlreadyReversedAsync(Guid expenseId, CancellationToken cancellationToken = default);

    Task<bool> StaffExistsAsync(Guid userId, CancellationToken cancellationToken = default);

    Task<StaffSalaryTerm?> LatestSalaryTermAsync(Guid staffUserId, CancellationToken cancellationToken = default);

    Task AddSalaryTermAsync(StaffSalaryTerm term, CancellationToken cancellationToken = default);

    /// <summary>The amount the admin approved for this person and month, or null when he has not set one.</summary>
    Task<StaffSalaryMonth?> SalaryMonthAsync(Guid staffUserId, DateOnly month, CancellationToken cancellationToken = default);

    Task AddSalaryMonthAsync(StaffSalaryMonth month, CancellationToken cancellationToken = default);

    Task AddConsumptionAsync(StaffConsumption consumption, CancellationToken cancellationToken = default);

    Task<StaffConsumption?> GetConsumptionAsync(Guid consumptionId, CancellationToken cancellationToken = default);

    /// <summary>The take already recorded under this key, so a retry returns the first row instead of charging twice.</summary>
    Task<StaffConsumption?> GetConsumptionByKeyAsync(string idempotencyKey, CancellationToken cancellationToken = default)
        => Task.FromResult<StaffConsumption?>(null);

    Task<bool> ConsumptionAlreadyReversedAsync(Guid consumptionId, CancellationToken cancellationToken = default);
}
