using GHOST.Application.Reads;
using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Infrastructure.Identity;
using Microsoft.EntityFrameworkCore;

namespace GHOST.Infrastructure.Persistence;

/// <summary>
/// Attendance and shift timeline over the append-only audit trail plus the shifts and sales rows.
/// Each method is a fixed number of aggregate queries for the whole range, never one query per row.
/// </summary>
public sealed class AttendanceQueries : IAttendanceQueries
{
    private readonly GHOSTDbContext _db;

    public AttendanceQueries(GHOSTDbContext db) => _db = db;

    public async Task<PagedResult<AttendanceEventDto>> ListEventsAsync(
        AttendanceFilter f,
        int page,
        int pageSize,
        CancellationToken cancellationToken)
    {
        var q = _db.AuditLogs.AsNoTracking().Where(a => a.At >= f.From && a.At < f.To);

        if (f.StaffUserId is { } staff) q = q.Where(a => a.UserId == staff);

        q = f.Kind switch
        {
            AttendanceKinds.Auth => q.Where(a => AttendanceKinds.AuthActions.Contains(a.Action)),
            AttendanceKinds.Shift => q.Where(a => AttendanceKinds.ShiftActions.Contains(a.Action)),
            AttendanceKinds.Sale => q.Where(a => AttendanceKinds.SaleActions.Contains(a.Action)),
            AttendanceKinds.Change => q.Where(a => !AttendanceKinds.TrackedActions.Contains(a.Action)),
            _ => q
        };

        var total = await q.CountAsync(cancellationToken);

        var rows = await (
            from a in q.OrderByDescending(a => a.At).Skip((page - 1) * pageSize).Take(pageSize)
            join u in _db.Users.AsNoTracking() on a.UserId equals u.Id into users
            from u in users.DefaultIfEmpty()
            orderby a.At descending
            select new
            {
                a.Id,
                a.At,
                a.UserId,
                UserName = u == null ? null : u.FullName,
                a.ActorType,
                a.Action,
                a.EntityType,
                a.EntityId,
                a.NewValues
            }).ToListAsync(cancellationToken);

        var items = rows.Select(row =>
        {
            var details = AttendanceEventDetails.FromJson(row.NewValues);
            return new AttendanceEventDto(
                row.Id,
                row.At,
                row.UserId,
                row.UserName,
                row.ActorType,
                row.Action,
                AttendanceKinds.Of(row.Action),
                row.EntityType,
                row.EntityId,
                details.Amount,
                details.InvoiceNumber,
                details.Note);
        }).ToList();

        return new PagedResult<AttendanceEventDto>(items, page, pageSize, total);
    }

    public async Task<IReadOnlyList<StaffAttendanceRow>> GetStaffSummaryAsync(
        DateTimeOffset from,
        DateTimeOffset to,
        CancellationToken cancellationToken)
    {
        var logins = await _db.AuditLogs.AsNoTracking()
            .Where(a => a.At >= from && a.At < to && a.Action == AttendanceKinds.LoginAction && a.UserId != null)
            .GroupBy(a => a.UserId!.Value)
            .Select(g => new { UserId = g.Key, Count = g.Count(), First = g.Min(a => a.At) })
            .ToListAsync(cancellationToken);

        var logouts = await _db.AuditLogs.AsNoTracking()
            .Where(a => a.At >= from && a.At < to && a.Action == AttendanceKinds.LogoutAction && a.UserId != null)
            .GroupBy(a => a.UserId!.Value)
            .Select(g => new { UserId = g.Key, Last = g.Max(a => a.At) })
            .ToListAsync(cancellationToken);

        var opened = await _db.Shifts.AsNoTracking()
            .Where(s => s.OpenedAt >= from && s.OpenedAt < to)
            .GroupBy(s => s.StaffUserId)
            .Select(g => new { UserId = g.Key, Count = g.Count() })
            .ToListAsync(cancellationToken);

        var closed = await _db.Shifts.AsNoTracking()
            .Where(s => s.ClosedAt != null && s.ClosedAt >= from && s.ClosedAt < to)
            .GroupBy(s => s.StaffUserId)
            .Select(g => new { UserId = g.Key, Count = g.Count(), Difference = g.Sum(s => s.CashDifference) })
            .ToListAsync(cancellationToken);

        var billed = await _db.Sales.AsNoTracking()
            .Where(s => s.PaidAt != null && s.PaidAt >= from && s.PaidAt < to
                        && (s.Status == SaleStatus.Paid || s.Status == SaleStatus.Refunded))
            .GroupBy(s => s.CreatedById)
            .Select(g => new { UserId = g.Key, Count = g.Count(), Total = g.Sum(s => s.Total) })
            .ToListAsync(cancellationToken);

        var refunded = await _db.Set<Refund>().AsNoTracking()
            .Where(r => r.CreatedAt >= from && r.CreatedAt < to)
            .GroupBy(r => r.ApprovedById)
            .Select(g => new { UserId = g.Key, Count = g.Count(), Total = g.Sum(r => r.Amount) })
            .ToListAsync(cancellationToken);

        var ids = logins.Select(x => x.UserId)
            .Concat(logouts.Select(x => x.UserId))
            .Concat(opened.Select(x => x.UserId))
            .Concat(closed.Select(x => x.UserId))
            .Concat(billed.Select(x => x.UserId))
            .Concat(refunded.Select(x => x.UserId))
            .Distinct()
            .ToList();

        if (ids.Count == 0) return [];

        var names = await _db.Users.AsNoTracking()
            .Where(u => ids.Contains(u.Id))
            .Select(u => new { u.Id, u.FullName })
            .ToListAsync(cancellationToken);

        var nameById = names.ToDictionary(x => x.Id, x => (string?)x.FullName);
        var loginsById = logins.ToDictionary(x => x.UserId);
        var logoutsById = logouts.ToDictionary(x => x.UserId);
        var openedById = opened.ToDictionary(x => x.UserId, x => x.Count);
        var closedById = closed.ToDictionary(x => x.UserId);
        var billedById = billed.ToDictionary(x => x.UserId);
        var refundedById = refunded.ToDictionary(x => x.UserId);

        return ids
            .Select(id => new StaffAttendanceRow(
                id,
                nameById.GetValueOrDefault(id),
                loginsById.GetValueOrDefault(id)?.Count ?? 0,
                loginsById.GetValueOrDefault(id)?.First,
                logoutsById.GetValueOrDefault(id)?.Last,
                openedById.GetValueOrDefault(id),
                closedById.GetValueOrDefault(id)?.Count ?? 0,
                billedById.GetValueOrDefault(id)?.Count ?? 0,
                billedById.GetValueOrDefault(id)?.Total ?? 0m,
                refundedById.GetValueOrDefault(id)?.Count ?? 0,
                refundedById.GetValueOrDefault(id)?.Total ?? 0m,
                closedById.GetValueOrDefault(id)?.Difference ?? 0m))
            .OrderByDescending(row => row.SalesTotal)
            .ThenBy(row => row.UserName)
            .ToList();
    }

    public async Task<IReadOnlyList<ShiftAttendanceRow>> GetShiftSummaryAsync(
        DateTimeOffset from,
        DateTimeOffset to,
        Guid? staffUserId,
        CancellationToken cancellationToken)
    {
        var q = _db.Shifts.AsNoTracking().Where(s => s.OpenedAt >= from && s.OpenedAt < to);
        if (staffUserId is { } staff) q = q.Where(s => s.StaffUserId == staff);

        var shifts = await (
            from s in q.OrderByDescending(s => s.OpenedAt).Take(MaxShifts)
            join u in _db.Users.AsNoTracking() on s.StaffUserId equals u.Id into users
            from u in users.DefaultIfEmpty()
            orderby s.OpenedAt descending
            select new
            {
                s.Id,
                s.BusinessDayId,
                s.StaffUserId,
                StaffName = u == null ? null : u.FullName,
                s.Status,
                s.OpenedAt,
                s.ClosedAt,
                s.OpeningCash,
                s.ActualCash,
                s.CashDifference
            }).ToListAsync(cancellationToken);

        var ids = shifts.Select(s => s.Id).ToList();
        var billed = new Dictionary<Guid, (int Count, decimal Total)>();

        if (ids.Count > 0)
        {
            var rows = await _db.Sales.AsNoTracking()
                .Where(s => ids.Contains(s.ShiftId)
                            && (s.Status == SaleStatus.Paid || s.Status == SaleStatus.Refunded))
                .GroupBy(s => s.ShiftId)
                .Select(g => new { ShiftId = g.Key, Count = g.Count(), Total = g.Sum(s => s.Total) })
                .ToListAsync(cancellationToken);

            foreach (var row in rows) billed[row.ShiftId] = (row.Count, row.Total);
        }

        return shifts
            .Select(s => new ShiftAttendanceRow(
                s.Id,
                s.BusinessDayId,
                s.StaffUserId,
                s.StaffName,
                s.Status,
                s.OpenedAt,
                s.ClosedAt,
                s.OpeningCash,
                s.ActualCash,
                s.CashDifference,
                billed.TryGetValue(s.Id, out var totals) ? totals.Count : 0,
                billed.TryGetValue(s.Id, out var money) ? money.Total : 0m))
            .ToList();
    }

    /// <summary>A range is at most 62 days, so one day's shifts never reach this. It keeps the answer bounded.</summary>
    private const int MaxShifts = 500;
}
