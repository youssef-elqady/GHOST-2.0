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

    private IQueryable<DebtRow> Rows()
        => from s in _db.Sales.AsNoTracking()
           where s.DebtAmount > 0 && s.Status != SaleStatus.Refunded
           let paid = _db.DebtPayments.Where(p => p.SaleId == s.Id).Sum(p => (decimal?)p.Amount) ?? 0m
           select new DebtRow(
               s.Id, s.InvoiceNumber, s.DebtCustomerName!, s.DebtAmount, paid, s.DebtAmount - paid,
               s.PaidAt ?? s.CreatedAt,
               paid >= s.DebtAmount ? "Settled" : paid > 0 ? "Partial" : "Open");

    public async Task<DebtSummary> ListAsync(string? status, string? search, CancellationToken cancellationToken = default)
    {
        var q = Rows();
        if (!string.IsNullOrWhiteSpace(status)) q = q.Where(r => r.Status == status);
        if (!string.IsNullOrWhiteSpace(search)) { var t = search.Trim(); q = q.Where(r => r.CustomerName.Contains(t) || r.InvoiceNumber.Contains(t)); }
        var items = await q.OrderByDescending(r => r.CreatedAt).Take(500).ToListAsync(cancellationToken);
        var outstanding = await Rows().Where(r => r.Remaining > 0).SumAsync(r => (decimal?)r.Remaining, cancellationToken) ?? 0m;
        var open = await Rows().CountAsync(r => r.Remaining > 0, cancellationToken);
        return new DebtSummary(items, outstanding, open);
    }

    public async Task<DebtDetail?> GetAsync(Guid saleId, CancellationToken cancellationToken = default)
    {
        var debt = await Rows().FirstOrDefaultAsync(r => r.SaleId == saleId, cancellationToken);
        if (debt is null) return null;
        var payments = await _db.DebtPayments.AsNoTracking().Where(p => p.SaleId == saleId).OrderBy(p => p.CreatedAt)
            .Select(p => new DebtPaymentRow(p.Id, p.Amount, p.CreatedAt, p.Note)).ToListAsync(cancellationToken);
        return new DebtDetail(debt, payments);
    }
}
