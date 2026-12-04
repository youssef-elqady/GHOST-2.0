using GHOST.Application.Debts;
using GHOST.Domain.Common;
using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace GHOST.Infrastructure.Persistence;

/// <summary>
/// Reads the debts as people, not as rows: an invoice debt and a hand-written debt on the same customer are one person
/// with one total and a breakdown. Grouping key: the customer, then the worker, then the folded name, so two spellings
/// of the same free name land together the same way every other name match in the app does.
/// </summary>
public sealed class PeopleDebtQueries : IPeopleDebtQueries
{
    private readonly GHOSTDbContext _db;

    public PeopleDebtQueries(GHOSTDbContext db) => _db = db;

    public async Task<IReadOnlyList<PersonDebtRow>> ListAsync(string? search, CancellationToken cancellationToken = default)
    {
        var sources = new List<(string Key, string Name, DebtSourceRow Row)>();

        // Invoice debts: the unpaid part of a sale, with the name the cashier wrote or the customer it belongs to.
        var invoiceDebts = await _db.Sales.AsNoTracking()
            // A refunded sale is not a debt (reviewer round 5, 4 Dec 2026, P2). Refunding cancels the unpaid part but the
            // amount columns keep their values, so without this the person stayed in the list and the oldest-first payment
            // tried to pay a cancelled debt - which the handler refuses, rolling back the whole person payment.
            .Where(s => s.DebtAmount > 0 && s.DebtAmount - s.DebtPaid > 0 && s.Status != SaleStatus.Refunded)
            .Select(s => new { s.Id, s.InvoiceNumber, s.DebtCustomerName, s.CustomerId, s.DebtAmount, s.DebtPaid, At = s.PaidAt ?? s.CreatedAt })
            .ToListAsync(cancellationToken);

        // Every customer, so a debt written by hand with a name that is already a customer joins that customer instead of
        // standing next to him as a second person. Only unambiguous names map: two customers sharing a folded name keep
        // their own rows rather than one of them silently absorbing the other.
        var allCustomers = await _db.Customers.AsNoTracking()
            .Select(c => new { c.Id, c.Name })
            .ToListAsync(cancellationToken);
        var customerNames = allCustomers.ToDictionary(c => c.Id, c => c.Name);

        // Owner, 4 Dec 2026 04:50: a typed name never attaches to a customer record. Only a customer picked from the list
        // groups under that person; a free-typed name is its own entry, grouped only with typed entries of the same folded
        // name. Name matching here used to attach a typed debt to a customer silently, which is exactly what he ruled out.
        string KeyOf(Guid? customerId, Guid? workerId, string? name)
        {
            if (customerId is { } cid)
                return $"customer:{cid}";
            if (workerId is { } wid)
                return $"worker:{wid}";
            return $"name:{NameNormalizer.Fold(name ?? string.Empty)}";
        }

        foreach (var d in invoiceDebts)
        {
            var name = d.CustomerId is { } cid && customerNames.TryGetValue(cid, out var cn) && !string.IsNullOrWhiteSpace(cn)
                ? cn
                : (d.DebtCustomerName ?? "بدون اسم");
            var key = KeyOf(d.CustomerId, null, name);
            sources.Add((key, name, new DebtSourceRow(
                "Invoice", d.Id, d.InvoiceNumber, d.At, d.DebtAmount, d.DebtPaid, d.DebtAmount - d.DebtPaid)));
        }

        // Hand-written debts: open ones only. A settled or reversed entry keeps its own history and is not part of a total.
        var manual = await _db.Set<ManualDebt>().AsNoTracking()
            .Where(m => m.Status == ManualDebtStatus.Open && m.Amount - m.SettledAmount > 0)
            .Select(m => new { m.Id, m.DebtorName, m.CustomerId, m.WorkerId, m.Amount, m.SettledAmount, m.Reason, m.CreatedAt })
            .ToListAsync(cancellationToken);

        foreach (var m in manual)
        {
            var key = KeyOf(m.CustomerId, m.WorkerId, m.DebtorName);
            sources.Add((key, m.DebtorName, new DebtSourceRow(
                "Manual", m.Id, m.Reason, m.CreatedAt, m.Amount, m.SettledAmount, m.Amount - m.SettledAmount)));
        }

        var filtered = string.IsNullOrWhiteSpace(search)
            ? sources
            : sources.Where(s => NameNormalizer.Fold(s.Name).Contains(NameNormalizer.Fold(search!), StringComparison.Ordinal)).ToList();

        return filtered
            .GroupBy(s => s.Key)
            .Select(g => new PersonDebtRow(
                g.Key,
                g.Select(s => s.Name).FirstOrDefault(n => !string.IsNullOrWhiteSpace(n)) ?? "بدون اسم",
                g.Sum(s => s.Row.Amount),
                g.Sum(s => s.Row.Paid),
                g.Sum(s => s.Row.Remaining),
                g.Select(s => s.Row).OrderBy(r => r.At).ToList()))
            .OrderByDescending(p => p.Remaining)
            .ThenBy(p => p.Name, StringComparer.Ordinal)
            .ToList();
    }

    public async Task<bool> HasPaymentWithKeyAsync(string key, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(key))
            return false;

        return await _db.Set<DebtPayment>().AsNoTracking().AnyAsync(p => p.IdempotencyKey == key, cancellationToken)
            || await _db.Set<ManualDebtSettlement>().AsNoTracking().AnyAsync(s => s.IdempotencyKey == key, cancellationToken);
    }

    public async Task<decimal?> PaidWithKeyAsync(string key, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(key))
            return null;
        var onInvoice = await _db.Set<DebtPayment>().AsNoTracking().Where(p => p.IdempotencyKey == key).Select(p => (decimal?)p.Amount).FirstOrDefaultAsync(cancellationToken);
        if (onInvoice is not null)
            return onInvoice;
        return await _db.Set<ManualDebtSettlement>().AsNoTracking().Where(s => s.IdempotencyKey == key).Select(s => (decimal?)s.Amount).FirstOrDefaultAsync(cancellationToken);
    }
}
