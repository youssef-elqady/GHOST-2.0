using GHOST.Application.Debts;
using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace GHOST.Infrastructure.Persistence.Repositories;

public sealed class StaffDebtStore : IStaffDebtStore
{
    private readonly GHOSTDbContext _db;
    public StaffDebtStore(GHOSTDbContext db) => _db = db;

    private IQueryable<Sale> OpenSales()
        => _db.Sales.Where(s => s.CustomerId != null && s.DebtAmount > s.DebtPaid && s.Status != SaleStatus.Refunded);

    public async Task<IReadOnlyList<StaffDebtDto>> ListOpenAsync(CancellationToken cancellationToken = default)
    {
        var totals = await OpenSales().AsNoTracking()
            .GroupBy(s => s.CustomerId!.Value)
            .Select(g => new { CustomerId = g.Key, Remaining = g.Sum(x => x.DebtAmount - x.DebtPaid) })
            .ToListAsync(cancellationToken);
        var ids = totals.Select(t => t.CustomerId).ToList();
        var names = await _db.Customers.AsNoTracking().Where(c => ids.Contains(c.Id)).ToDictionaryAsync(c => c.Id, c => c.Name, cancellationToken);
        return totals.Where(t => t.Remaining > 0)
            .Select(t => new StaffDebtDto(t.CustomerId, names.GetValueOrDefault(t.CustomerId, string.Empty), t.Remaining))
            .OrderBy(d => d.CustomerName).ToList();
    }

    public async Task<StaffDebtDto?> GetOpenAsync(Guid customerId, CancellationToken cancellationToken = default)
    {
        var remaining = await OpenSales().AsNoTracking().Where(s => s.CustomerId == customerId)
            .SumAsync(s => (decimal?)(s.DebtAmount - s.DebtPaid), cancellationToken) ?? 0m;
        if (remaining <= 0) return null;
        var name = await _db.Customers.AsNoTracking().Where(c => c.Id == customerId).Select(c => c.Name).FirstOrDefaultAsync(cancellationToken);
        return name is null ? null : new StaffDebtDto(customerId, name, remaining);
    }

    public async Task<IReadOnlyList<Sale>> OpenSalesOldestFirstAsync(Guid customerId, CancellationToken cancellationToken = default)
        => await OpenSales().Where(s => s.CustomerId == customerId).OrderBy(s => s.CreatedAt).ThenBy(s => s.InvoiceNumber).ToListAsync(cancellationToken);

    public Task<Customer?> GetCustomerAsync(Guid customerId, CancellationToken cancellationToken = default)
        => _db.Customers.AsNoTracking().FirstOrDefaultAsync(c => c.Id == customerId, cancellationToken);

    public Task<DebtPayment?> GetPaymentByKeyAsync(Guid userId, string key, CancellationToken cancellationToken = default)
        => _db.DebtPayments.AsNoTracking().FirstOrDefaultAsync(p => p.CreatedById == userId && p.IdempotencyKey == key, cancellationToken);

    public async Task AddPaymentAsync(DebtPayment payment, CancellationToken cancellationToken = default)
        => await _db.DebtPayments.AddAsync(payment, cancellationToken);
}
