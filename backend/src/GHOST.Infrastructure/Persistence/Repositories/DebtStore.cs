using GHOST.Application.Debts;
using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace GHOST.Infrastructure.Persistence.Repositories;

public sealed class DebtStore : IDebtStore
{
    private readonly GHOSTDbContext _db;

    public DebtStore(GHOSTDbContext db) => _db = db;

    public Task<Sale?> GetSaleAsync(Guid saleId, CancellationToken cancellationToken = default)
        => _db.Sales.FirstOrDefaultAsync(s => s.Id == saleId, cancellationToken);

    public async Task<decimal> PaidAsync(Guid saleId, CancellationToken cancellationToken = default)
        => await _db.DebtPayments.AsNoTracking().Where(p => p.SaleId == saleId).SumAsync(p => (decimal?)p.Amount, cancellationToken) ?? 0m;

    public Task<DebtPayment?> GetByKeyAsync(Guid userId, string key, CancellationToken cancellationToken = default)
        => _db.DebtPayments.AsNoTracking().FirstOrDefaultAsync(p => p.CreatedById == userId && p.IdempotencyKey == key, cancellationToken);

    public async Task AddAsync(DebtPayment payment, CancellationToken cancellationToken = default)
        => await _db.DebtPayments.AddAsync(payment, cancellationToken);

    private IQueryable<Sale> Debts()
        => _db.Sales.AsNoTracking().Where(s => s.DebtAmount > 0 && s.Status != SaleStatus.Refunded);

    private static DebtRow ToRow(Sale s, IReadOnlyDictionary<Guid, string> names)
        => new(s.Id, s.InvoiceNumber, s.DebtCustomerName ?? string.Empty, s.DebtAmount, s.DebtPaid, s.DebtAmount - s.DebtPaid,
            s.PaidAt ?? s.CreatedAt, s.DebtPaid >= s.DebtAmount ? "Settled" : s.DebtPaid > 0 ? "Partial" : "Open",
            s.ShiftId, names.GetValueOrDefault(s.CreatedById));

    private async Task<Dictionary<Guid, string>> NamesAsync(IEnumerable<Sale> sales, CancellationToken ct)
    {
        var ids = sales.Select(s => s.CreatedById).Distinct().ToList();
        return await _db.Set<GHOST.Infrastructure.Identity.ApplicationUser>().AsNoTracking()
            .Where(u => ids.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
    }

    public async Task<DebtSummary> ListAsync(string? status, string? search, CancellationToken cancellationToken = default)
    {
        var q = Debts();
        if (status == "Settled") q = q.Where(s => s.DebtPaid >= s.DebtAmount);
        else if (status == "Partial") q = q.Where(s => s.DebtPaid > 0 && s.DebtPaid < s.DebtAmount);
        else if (status == "Open") q = q.Where(s => s.DebtPaid == 0);
        if (!string.IsNullOrWhiteSpace(search)) { var t = search.Trim(); q = q.Where(s => s.DebtCustomerName!.Contains(t) || s.InvoiceNumber.Contains(t)); }
        var sales = await q.OrderByDescending(s => s.PaidAt ?? s.CreatedAt).Take(500).ToListAsync(cancellationToken);
        // The totals follow the same filter and search as the list. They used to be measured over every open debt, so a
        // filtered screen showed a total from debts it was not showing, and the list itself is capped at 500
        // (15 Dec 2026).
        var outstanding = await q.Where(s => s.DebtPaid < s.DebtAmount)
            .SumAsync(s => (decimal?)(s.DebtAmount - s.DebtPaid), cancellationToken) ?? 0m;
        var open = await q.CountAsync(s => s.DebtPaid < s.DebtAmount, cancellationToken);
        var names = await NamesAsync(sales, cancellationToken);
        return new DebtSummary(sales.Select(x => ToRow(x, names)).ToList(), outstanding, open);
    }

    public async Task<DebtDetail?> GetAsync(Guid saleId, CancellationToken cancellationToken = default)
    {
        var sale = await Debts().FirstOrDefaultAsync(s => s.Id == saleId, cancellationToken);
        if (sale is null) return null;
        var payments = await _db.DebtPayments.AsNoTracking().Where(p => p.SaleId == saleId).OrderBy(p => p.CreatedAt)
            .Select(p => new DebtPaymentRow(p.Id, p.Amount, p.CreatedAt, p.Note)).ToListAsync(cancellationToken);
        return new DebtDetail(ToRow(sale, await NamesAsync(new[] { sale }, cancellationToken)), payments);
    }
}
