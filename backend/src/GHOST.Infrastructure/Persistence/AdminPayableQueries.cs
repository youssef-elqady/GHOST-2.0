using GHOST.Application.Payables;
using GHOST.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace GHOST.Infrastructure.Persistence;

/// <summary>
/// Reads the admin's payables from the rows themselves: a payable counts for what it is worth minus what came back, and
/// one whose expense was reversed counts for nothing. Nothing is stored twice, so the report and the rows cannot
/// disagree.
/// </summary>
public sealed class AdminPayableQueries : IAdminPayableQueries
{
    private readonly GHOSTDbContext _db;

    public AdminPayableQueries(GHOSTDbContext db) => _db = db;

    public async Task<AdminPayablePage> GetAsync(DateTimeOffset? from, DateTimeOffset? to, CancellationToken cancellationToken = default)
    {
        var query = _db.AdminPayables.AsNoTracking();
        if (from is { } start)
            query = query.Where(p => p.IncurredAt >= start);
        if (to is { } end)
            query = query.Where(p => p.IncurredAt < end);

        var rows = await query.OrderByDescending(p => p.IncurredAt).Take(2000).ToListAsync(cancellationToken);

        var expenseIds = rows.Where(r => r.ExpenseEntryId is not null).Select(r => r.ExpenseEntryId!.Value).ToList();
        var cancelled = expenseIds.Count == 0
            ? new HashSet<Guid>()
            : (await _db.ExpenseEntries.AsNoTracking()
                .Where(e => e.ReversalOfId != null && expenseIds.Contains(e.ReversalOfId.Value))
                .Select(e => e.ReversalOfId!.Value)
                .ToListAsync(cancellationToken)).ToHashSet();

        var payerIds = rows.Select(r => r.CreatedById).Distinct().ToList();
        var payers = await _db.Users.AsNoTracking()
            .Where(u => payerIds.Contains(u.Id))
            .Select(u => new { u.Id, u.FullName, u.UserName })
            .ToListAsync(cancellationToken);
        string NameOf(Guid id) => payers.FirstOrDefault(p => p.Id == id)?.FullName
            ?? payers.FirstOrDefault(p => p.Id == id)?.UserName
            ?? string.Empty;

        var items = rows
            .Select(r => new AdminPayableRow(
                r.Id,
                r.IncurredAt,
                r.Reason,
                r.Amount,
                r.SettledAmount,
                r.Amount - r.SettledAmount,
                r.ExpenseEntryId,
                r.CreatedById,
                NameOf(r.CreatedById),
                r.ExpenseEntryId is { } id && cancelled.Contains(id)))
            .ToList();

        var ids = rows.Select(r => r.Id).ToList();
        var settlements = ids.Count == 0
            ? new List<AdminPayableSettlementRow>()
            : await _db.Set<AdminPayableSettlement>().AsNoTracking()
                .Where(s => ids.Contains(s.PayableId))
                .OrderByDescending(s => s.PaidAt)
                .Take(500)
                .Select(s => new AdminPayableSettlementRow(s.Id, s.PayableId, s.PaidAt, s.Amount, s.CashTransactionId, s.DrawId))
                .ToListAsync(cancellationToken);

        var live = items.Where(i => !i.IsCancelled).ToList();
        var people = live
            .GroupBy(i => i.PayerId)
            .Select(g => new AdminPayablePersonRow(
                g.Key,
                g.First().PayerName,
                g.Sum(i => i.Amount),
                g.Sum(i => i.Settled),
                g.Sum(i => i.Remaining)))
            .OrderByDescending(p => p.Remaining)
            .ToList();

        return new AdminPayablePage(
            items,
            settlements,
            people,
            live.Sum(i => i.Amount),
            live.Sum(i => i.Settled),
            live.Sum(i => i.Remaining));
    }
}
