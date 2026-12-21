using GHOST.Application.Abstractions.Persistence;
using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace GHOST.Infrastructure.Persistence.Repositories;

public sealed class MoneyLedgerRepository : IMoneyLedgerRepository
{
    private readonly GHOSTDbContext _dbContext;

    public MoneyLedgerRepository(GHOSTDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public Task<bool> SupplierHasReceiptsAsync(string supplierName, CancellationToken cancellationToken = default)
    {
        var name = (supplierName ?? string.Empty).Trim();
        if (name.Length == 0)
            return Task.FromResult(false);

        return _dbContext.StockReceipts.AsNoTracking()
            .AnyAsync(r => r.SupplierName == name, cancellationToken);
    }

    public async Task<decimal> SupplierBalanceAsync(string supplierName, CancellationToken cancellationToken = default)
    {
        var name = (supplierName ?? string.Empty).Trim();
        if (name.Length == 0)
            return 0m;

        var credit = await _dbContext.StockReceipts.AsNoTracking()
            .Where(r => r.SupplierName == name
                        && r.Status == StockReceiptStatus.Approved
                        && r.PaymentTerms == StockReceiptPaymentTerms.OnCredit)
            .SumAsync(r => (decimal?)r.TotalCost, cancellationToken) ?? 0m;

        // A repayment is money paid against a credit purchase. A payment attached to a receipt that was paid in cash (or
        // an opening balance) settled goods whose money already left the drawer when they arrived, so it is not a
        // repayment: counting it here took it off a debt that was never recorded and drove the balance below zero.
        var paid = await _dbContext.SupplierPayments.AsNoTracking()
            .Where(p => p.SupplierName == name
                        && (p.ReceiptId == null
                            || _dbContext.StockReceipts.Any(r => r.Id == p.ReceiptId
                                                                && r.PaymentTerms == StockReceiptPaymentTerms.OnCredit)))
            .SumAsync(p => (decimal?)(p.ReversalOfId == null ? p.Amount : -p.Amount), cancellationToken) ?? 0m;

        return decimal.Round(credit - paid, 2, MidpointRounding.AwayFromZero);
    }

    public async Task AddPaymentAsync(SupplierPayment payment, CancellationToken cancellationToken = default)
        => await _dbContext.SupplierPayments.AddAsync(payment, cancellationToken);

    public Task<StockReceiptStatus?> ReceiptStatusAsync(Guid receiptId, CancellationToken cancellationToken = default)
        => _dbContext.StockReceipts.AsNoTracking()
            .Where(r => r.Id == receiptId)
            .Select(r => (StockReceiptStatus?)r.Status)
            .FirstOrDefaultAsync(cancellationToken);

    public Task<SupplierPayment?> GetPaymentAsync(Guid paymentId, CancellationToken cancellationToken = default)
        => _dbContext.SupplierPayments.FirstOrDefaultAsync(p => p.Id == paymentId, cancellationToken);

    public Task<bool> PaymentAlreadyReversedAsync(Guid paymentId, CancellationToken cancellationToken = default)
        => _dbContext.SupplierPayments.AsNoTracking().AnyAsync(p => p.ReversalOfId == paymentId, cancellationToken);

    public async Task AddExpenseAsync(ExpenseEntry entry, CancellationToken cancellationToken = default)
        => await _dbContext.ExpenseEntries.AddAsync(entry, cancellationToken);

    public Task<ExpenseEntry?> GetExpenseAsync(Guid expenseId, CancellationToken cancellationToken = default)
        => _dbContext.ExpenseEntries.FirstOrDefaultAsync(e => e.Id == expenseId, cancellationToken);

    public Task<ExpenseEntry?> ExpenseForCashTransactionAsync(Guid cashTransactionId, CancellationToken cancellationToken = default)
        => _dbContext.ExpenseEntries.AsNoTracking().FirstOrDefaultAsync(e => e.CashTransactionId == cashTransactionId, cancellationToken);

    public Task<ExpenseEntry?> ExpenseByIdempotencyKeyAsync(Guid createdById, string idempotencyKey, CancellationToken cancellationToken = default)
    {
        var key = (idempotencyKey ?? string.Empty).Trim();
        if (key.Length == 0) return Task.FromResult<ExpenseEntry?>(null);
        return _dbContext.ExpenseEntries.AsNoTracking()
            .FirstOrDefaultAsync(e => e.CreatedById == createdById && e.IdempotencyKey == key, cancellationToken);
    }

    public Task<bool> ExpenseAlreadyReversedAsync(Guid expenseId, CancellationToken cancellationToken = default)
        => _dbContext.ExpenseEntries.AsNoTracking().AnyAsync(e => e.ReversalOfId == expenseId, cancellationToken);

    public Task<bool> StaffExistsAsync(Guid userId, CancellationToken cancellationToken = default)
        => _dbContext.Users.AsNoTracking().AnyAsync(u => u.Id == userId, cancellationToken);

    public Task<StaffSalaryTerm?> LatestSalaryTermAsync(Guid staffUserId, CancellationToken cancellationToken = default)
        => _dbContext.StaffSalaryTerms.AsNoTracking()
            .Where(t => t.StaffUserId == staffUserId)
            .OrderByDescending(t => t.EffectiveFrom)
            .ThenByDescending(t => t.CreatedAt)
            .FirstOrDefaultAsync(cancellationToken);

    public async Task AddSalaryTermAsync(StaffSalaryTerm term, CancellationToken cancellationToken = default)
        => await _dbContext.StaffSalaryTerms.AddAsync(term, cancellationToken);

    public Task<StaffSalaryMonth?> SalaryMonthAsync(Guid staffUserId, DateOnly month, CancellationToken cancellationToken = default)
        => _dbContext.StaffSalaryMonths.FirstOrDefaultAsync(m => m.StaffUserId == staffUserId && m.Month == month, cancellationToken);

    public async Task AddSalaryMonthAsync(StaffSalaryMonth month, CancellationToken cancellationToken = default)
        => await _dbContext.StaffSalaryMonths.AddAsync(month, cancellationToken);

    public async Task AddConsumptionAsync(StaffConsumption consumption, CancellationToken cancellationToken = default)
        => await _dbContext.StaffConsumptions.AddAsync(consumption, cancellationToken);

    public Task<StaffConsumption?> GetConsumptionAsync(Guid consumptionId, CancellationToken cancellationToken = default)
        => _dbContext.StaffConsumptions.FirstOrDefaultAsync(c => c.Id == consumptionId, cancellationToken);

    public Task<StaffConsumption?> GetConsumptionByKeyAsync(string idempotencyKey, CancellationToken cancellationToken = default)
    {
        var key = (idempotencyKey ?? string.Empty).Trim();
        if (key.Length == 0) return Task.FromResult<StaffConsumption?>(null);
        return _dbContext.StaffConsumptions.FirstOrDefaultAsync(c => c.IdempotencyKey == key, cancellationToken);
    }

    public Task<bool> ConsumptionAlreadyReversedAsync(Guid consumptionId, CancellationToken cancellationToken = default)
        => _dbContext.StaffConsumptions.AsNoTracking().AnyAsync(c => c.ReversalOfId == consumptionId, cancellationToken);
}
