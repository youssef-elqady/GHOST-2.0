using GHOST.Application.Debts;
using GHOST.Domain.Common;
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

    /// <summary>One person's open debt is a short answer; a search that matches everyone is still a search, not a register.</summary>
    private const int MaxRows = 50;

    public async Task<IReadOnlyList<StaffDebtDto>> ListOpenAsync(string? search, CancellationToken cancellationToken = default)
    {
        // The name is the whole question (owner, 4 Dec 2026). No name, no answer: the list of everyone who owes is the
        // Admin's register at /api/debts, and a cashier never reads it.
        var folded = NameNormalizer.Fold(search ?? string.Empty);
        if (folded.Length == 0)
            return Array.Empty<StaffDebtDto>();

        var people = await _db.Customers.AsNoTracking()
            .Where(c => c.NormalizedName.Contains(folded))
            .OrderBy(c => c.Name)
            .Take(MaxRows)
            .Select(c => new { c.Id, c.Name })
            .ToListAsync(cancellationToken);
        if (people.Count == 0)
            return Array.Empty<StaffDebtDto>();

        var wanted = people.Select(p => p.Id).ToList();
        var totals = await OpenSales().AsNoTracking()
            .Where(s => wanted.Contains(s.CustomerId!.Value))
            .GroupBy(s => s.CustomerId!.Value)
            .Select(g => new { CustomerId = g.Key, Remaining = g.Sum(x => x.DebtAmount - x.DebtPaid) })
            .ToListAsync(cancellationToken);
        var names = people.ToDictionary(p => p.Id, p => p.Name);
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
