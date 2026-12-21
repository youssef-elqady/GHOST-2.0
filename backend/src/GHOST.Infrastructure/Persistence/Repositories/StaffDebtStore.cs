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

    /// <summary>
    /// The people whose stored name holds this text. A partial name is a real question - the cashier may know only the first
    /// word - and the answer to it is a list of names to pick from, never a list of balances (owner, 20 Dec 2026).
    /// </summary>
    private IQueryable<Customer> NamedPeople(string folded)
        => _db.Customers.AsNoTracking().Where(c => c.NormalizedName.Contains(folded));

    public async Task<IReadOnlyList<StaffDebtDto>> ListOpenAsync(string? search, int take = StaffDebtsHandler.MaxNameMatches + 1,
        CancellationToken cancellationToken = default)
    {
        // The name is the whole question (owner, 4 Dec 2026). No name, no answer: the list of everyone who owes is the
        // Admin's register at /api/debts, and a cashier never reads it.
        var folded = NameNormalizer.Fold(search ?? string.Empty);
        if (folded.Length == 0 || folded.IndexOfAny(StaffDebtsHandler.Wildcards) >= 0)
            return Array.Empty<StaffDebtDto>();

        // Who still owes is decided first, and only then does the cap apply: a person who has paid in full must never take a
        // slot from somebody who has not. Taking the first 50 names and then joining their open invoices lost the debtor who
        // sorted past the cut, with nothing in the answer to say so.
        var open = OpenSales().AsNoTracking()
            .GroupBy(s => s.CustomerId!.Value)
            .Select(g => new { CustomerId = g.Key, Remaining = g.Sum(x => x.DebtAmount - x.DebtPaid) })
            .Where(t => t.Remaining > 0);

        var rows = await (from c in NamedPeople(folded)
                          join t in open on c.Id equals t.CustomerId
                          orderby c.Name
                          select new StaffDebtDto(c.Id, c.Name, t.Remaining))
            .Take(take)
            .ToListAsync(cancellationToken);

        return rows;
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
