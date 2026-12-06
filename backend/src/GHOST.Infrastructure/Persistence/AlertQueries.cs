using GHOST.Application.Alerts;
using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Infrastructure.Identity;
using Microsoft.EntityFrameworkCore;

namespace GHOST.Infrastructure.Persistence;

/// <summary>
/// Alert rules as set-based queries. Each rule is one bounded query over an indexed time column;
/// names are resolved once at the end, so there is no per-row lookup.
/// </summary>
public sealed class AlertQueries : IAlertQueries
{
    private const int MaxPerRule = 200;

    private readonly GHOSTDbContext _db;

    private readonly TimeProvider _time;

    public AlertQueries(GHOSTDbContext db, TimeProvider? time = null)
    {
        _db = db;
        _time = time ?? TimeProvider.System;
    }

    public async Task<IReadOnlyList<AlertDto>> GetAlertsAsync(
        DateTimeOffset rangeFrom, DateTimeOffset rangeTo, AlertThresholds t, CancellationToken cancellationToken = default)
    {
        var alerts = new List<AlertDto>();

        // 1. Closed shifts that are short. Every shortage is reported to the Admin; the threshold only sets how urgent it is.
        var shortages = await _db.Shifts.AsNoTracking()
            .Where(s => s.ClosedAt != null && s.ClosedAt >= rangeFrom && s.ClosedAt < rangeTo
                        && s.CashDifference != null && s.CashDifference < 0)
            .OrderByDescending(s => s.ClosedAt).Take(MaxPerRule)
            .Select(s => new { s.Id, s.StaffUserId, s.ClosedAt, s.CashDifference })
            .ToListAsync(cancellationToken);
        alerts.AddRange(shortages.Select(s => new AlertDto(
            AlertTypes.CashShortage, Severity(-s.CashDifference!.Value, t.CashShortageAmount), s.ClosedAt!.Value,
            "Shift", s.Id, s.StaffUserId, null, -s.CashDifference!.Value, t.CashShortageAmount, null)));

        // 1b. Closed shifts that have more cash than expected: information for the Admin, with the staff member named.
        var surpluses = await _db.Shifts.AsNoTracking()
            .Where(s => s.ClosedAt != null && s.ClosedAt >= rangeFrom && s.ClosedAt < rangeTo
                        && s.CashDifference != null && s.CashDifference > 0)
            .OrderByDescending(s => s.ClosedAt).Take(MaxPerRule)
            .Select(s => new { s.Id, s.StaffUserId, s.ClosedAt, s.CashDifference })
            .ToListAsync(cancellationToken);
        alerts.AddRange(surpluses.Select(s => new AlertDto(
            AlertTypes.CashSurplus, "Info", s.ClosedAt!.Value,
            "Shift", s.Id, s.StaffUserId, null, s.CashDifference!.Value, 0, null)));

        // 2. Many cancellations inside one shift, attributed to that shift's staff.
        var cancelled = await _db.Sessions.AsNoTracking()
            .Where(s => s.Status == SessionStatus.Cancelled && s.CancelledAt != null
                        && s.CancelledAt >= rangeFrom && s.CancelledAt < rangeTo && s.EndShiftId != null)
            .GroupBy(s => s.EndShiftId!.Value)
            .Select(g => new { ShiftId = g.Key, Count = g.Count(), Last = g.Max(x => x.CancelledAt) })
            .Where(g => g.Count >= t.CancellationsPerShift)
            .Take(MaxPerRule)
            .ToListAsync(cancellationToken);
        if (cancelled.Count > 0)
        {
            var shiftIds = cancelled.Select(c => c.ShiftId).ToList();
            var staffByShift = await _db.Shifts.AsNoTracking()
                .Where(s => shiftIds.Contains(s.Id))
                .ToDictionaryAsync(s => s.Id, s => s.StaffUserId, cancellationToken);
            alerts.AddRange(cancelled.Select(c => new AlertDto(
                AlertTypes.RepeatedCancellations, Severity(c.Count, t.CancellationsPerShift), c.Last!.Value,
                "Shift", c.ShiftId, staffByShift.GetValueOrDefault(c.ShiftId), null, c.Count,
                t.CancellationsPerShift, null)));
        }

        // 3. Big discounts. Integer-free comparison: discount * 100 >= subtotal * percent.
        var discounts = await _db.Sales.AsNoTracking()
            .Where(s => s.PaidAt != null && s.PaidAt >= rangeFrom && s.PaidAt < rangeTo
                        && (s.Status == SaleStatus.Paid || s.Status == SaleStatus.Refunded)
                        && s.Subtotal > 0 && s.DiscountAmount * 100 >= s.Subtotal * t.DiscountPercent)
            .OrderByDescending(s => s.PaidAt).Take(MaxPerRule)
            .Select(s => new { s.Id, s.InvoiceNumber, s.CreatedById, s.PaidAt, s.DiscountAmount, s.Subtotal })
            .ToListAsync(cancellationToken);
        alerts.AddRange(discounts.Select(s =>
        {
            var percent = Math.Round(s.DiscountAmount * 100m / s.Subtotal, 1);
            return new AlertDto(AlertTypes.LargeDiscount, Severity(percent, t.DiscountPercent), s.PaidAt!.Value,
                "Sale", s.Id, s.CreatedById, null, percent, t.DiscountPercent, s.InvoiceNumber);
        }));

        // 4. Large withdrawals, and every withdrawal categorized as Other.
        var other = WithdrawalCategoryOther;
        var withdrawals = await _db.CashTransactions.AsNoTracking()
            .Where(c => c.Type == CashTransactionType.Withdrawal && c.CreatedAt >= rangeFrom && c.CreatedAt < rangeTo
                        && (c.Amount >= t.WithdrawalAmount || c.Category == other))
            .OrderByDescending(c => c.CreatedAt).Take(MaxPerRule)
            .Select(c => new { c.Id, c.CreatedById, c.CreatedAt, c.Amount, c.Category })
            .ToListAsync(cancellationToken);
        alerts.AddRange(withdrawals.Select(c => new AlertDto(
            AlertTypes.LargeWithdrawal,
            c.Amount >= t.WithdrawalAmount ? Severity(c.Amount, t.WithdrawalAmount) : "Info",
            c.CreatedAt, "CashTransaction", c.Id, c.CreatedById, null, c.Amount, t.WithdrawalAmount, c.Category)));

        // 5. Approved stocktakes that lost stock, valued at average cost.
        var losses = await (
                from st in _db.Stocktakes.AsNoTracking()
                where st.Status == StocktakeStatus.Approved && st.DecidedAt != null
                      && st.DecidedAt >= rangeFrom && st.DecidedAt < rangeTo
                from i in st.Items
                join p in _db.Products.AsNoTracking() on i.ProductId equals p.Id
                where i.CountedQuantity != null && i.CountedQuantity < i.SystemQuantity
                group new { i, p } by new { st.Id, st.DecidedAt, st.StartedById } into g
                select new
                {
                    g.Key.Id,
                    g.Key.DecidedAt,
                    g.Key.StartedById,
                    Value = g.Sum(x => (x.i.SystemQuantity - x.i.CountedQuantity!.Value) * x.p.AvgCost)
                })
            .Where(x => x.Value >= t.StocktakeLossValue)
            .Take(MaxPerRule)
            .ToListAsync(cancellationToken);
        alerts.AddRange(losses.Select(l => new AlertDto(
            AlertTypes.StocktakeLoss, Severity(l.Value, t.StocktakeLossValue), l.DecidedAt!.Value,
            "Stocktake", l.Id, l.StartedById, null, Math.Round(l.Value, 2), t.StocktakeLossValue, null)));

        // 6. Backups that failed, and verified backups that could not be copied to the external drive.
        var backups = await _db.BackupRecords.AsNoTracking()
            .Where(b => b.CreatedAt >= rangeFrom && b.CreatedAt < rangeTo
                        && (b.Status == BackupStatus.Failed || b.ExternalCopyError != null))
            .OrderByDescending(b => b.CreatedAt).Take(MaxPerRule)
            .Select(b => new { b.Id, b.CreatedAt, b.Status, b.Error, b.ExternalCopyError })
            .ToListAsync(cancellationToken);
        alerts.AddRange(backups.Select(b => new AlertDto(
            b.Status == BackupStatus.Failed ? AlertTypes.BackupFailed : AlertTypes.ExternalBackupFailed,
            "Critical", b.CreatedAt, "BackupRecord", b.Id, null, null, 0, 0, b.Status == BackupStatus.Failed ? b.Error : b.ExternalCopyError)));

        // 7. Sessions waiting for an Admin after a power cut (always shown, whatever the range).
        var pending = await _db.Sessions.AsNoTracking()
            .Where(s => s.NeedsReview && s.Status == SessionStatus.Active)
            .OrderBy(s => s.OutageStartedAt).Take(MaxPerRule)
            .Select(s => new
            {
                s.Id,
                s.OutageEndedAt,
                DeviceId = s.Segments.Where(g => g.EndedAt == null).Select(g => (Guid?)g.DeviceId).FirstOrDefault()
            })
            .ToListAsync(cancellationToken);
        var pendingIds = pending.Where(s => s.DeviceId != null).Select(s => s.DeviceId!.Value).Distinct().ToList();
        var pendingNames = await _db.Devices.AsNoTracking().Where(d => pendingIds.Contains(d.Id)).ToDictionaryAsync(d => d.Id, d => d.Name, cancellationToken);
        alerts.AddRange(pending.Select(s => new AlertDto(
            AlertTypes.OutageReviewPending, "Critical", s.OutageEndedAt ?? rangeTo, "Session", s.Id, null, null, 0, 0,
            s.DeviceId is { } id && pendingNames.TryGetValue(id, out var name) ? name : null)));

        // 7a. Sessions closed automatically after a power cut. Info only: nothing waits for the Admin. Disappears once acknowledged.
        var closedByOutage = await _db.Sessions.AsNoTracking()
            .Where(s => s.OutageStartedAt != null && s.Status == SessionStatus.Completed && s.ReviewedAt == null)
            .OrderByDescending(s => s.OutageEndedAt).Take(MaxPerRule)
            .Select(s => new
            {
                s.Id,
                s.OutageEndedAt,
                DeviceId = s.Segments.OrderByDescending(g => g.StartedAt).Select(g => (Guid?)g.DeviceId).FirstOrDefault()
            })
            .ToListAsync(cancellationToken);
        var closedIds = closedByOutage.Where(s => s.DeviceId != null).Select(s => s.DeviceId!.Value).Distinct().ToList();
        var closedNames = await _db.Devices.AsNoTracking().Where(d => closedIds.Contains(d.Id)).ToDictionaryAsync(d => d.Id, d => d.Name, cancellationToken);
        alerts.AddRange(closedByOutage.Select(s => new AlertDto(
            AlertTypes.OutageAutoClosed, "Warning", s.OutageEndedAt ?? rangeTo, "Session", s.Id, null, null, 0, 0,
            s.DeviceId is { } id && closedNames.TryGetValue(id, out var name) ? name : null)));

        // 7b. A running session that has been paused for longer than the allowed minutes and is still paused. Always shown
        // (it is a live condition), derived from the open pause, so it disappears by itself when the session resumes or ends.
        var pausedCutoff = _time.GetUtcNow().AddMinutes(-Math.Max(1, t.PausedSessionMinutes));
        var pausedRows = await (
            from p in _db.SessionPauses.AsNoTracking()
            join seg in _db.SessionSegments.AsNoTracking() on p.SessionSegmentId equals seg.Id
            join s in _db.Sessions.AsNoTracking() on seg.SessionId equals s.Id
            join d in _db.Devices.AsNoTracking() on seg.DeviceId equals d.Id
            where p.EndedAt == null && seg.EndedAt == null && s.Status == SessionStatus.Active && p.StartedAt <= pausedCutoff
            orderby p.StartedAt
            select new { SessionId = s.Id, p.StartedAt, DeviceName = d.Name })
            .Take(MaxPerRule).ToListAsync(cancellationToken);
        var nowUtc = _time.GetUtcNow();
        alerts.AddRange(pausedRows.Select(r =>
        {
            var minutes = (decimal)Math.Floor((nowUtc - r.StartedAt).TotalMinutes);
            return new AlertDto(AlertTypes.PausedSessionTooLong, Severity(minutes, t.PausedSessionMinutes), r.StartedAt,
                "Session", r.SessionId, null, null, minutes, t.PausedSessionMinutes, r.DeviceName);
        }));

        // 8. Completed sessions with no invoice. Always shown, whatever the range, so it survives logout, page refresh and
        // shift change. It is derived from the data, so it disappears by itself once an invoice (Paid or Refunded) exists.
        // Actor: the Admin who approved it after an outage, else the user who completed it (audit log), else the
        // owner of the shift it ended in.
        var uninvoiced = await _db.Sessions.AsNoTracking()
            .Where(s => s.Status == SessionStatus.Completed && !s.IsVoided
                        && !_db.Sales.Any(x => x.SessionId == s.Id
                                               && (x.Status == SaleStatus.Paid || x.Status == SaleStatus.Refunded)))
            .OrderBy(s => s.UpdatedAt ?? s.CreatedAt).Take(MaxPerRule)
            .Select(s => new { s.Id, At = s.UpdatedAt ?? s.CreatedAt, s.EndShiftId, s.ReviewedById })
            .ToListAsync(cancellationToken);
        if (uninvoiced.Count > 0)
        {
            var sessionKeys = uninvoiced.Select(u => u.Id.ToString()).ToList();
            var completedBy = await _db.AuditLogs.AsNoTracking()
                .Where(a => a.Action == "Session.Completed" && a.EntityType == "Session"
                            && a.EntityId != null && sessionKeys.Contains(a.EntityId) && a.UserId != null)
                .Select(a => new { a.EntityId, a.UserId })
                .ToListAsync(cancellationToken);
            var actorBySession = completedBy
                .GroupBy(a => a.EntityId!)
                .ToDictionary(g => g.Key, g => g.First().UserId!.Value);
            var endShiftIds = uninvoiced.Where(u => u.EndShiftId != null).Select(u => u.EndShiftId!.Value).Distinct().ToList();
            var ownerByShift = await _db.Shifts.AsNoTracking()
                .Where(s => endShiftIds.Contains(s.Id))
                .ToDictionaryAsync(s => s.Id, s => s.StaffUserId, cancellationToken);
            alerts.AddRange(uninvoiced.Select(u => new AlertDto(
                AlertTypes.CompletedSessionNotInvoiced, "Warning", u.At, "Session", u.Id,
                u.ReviewedById
                    ?? (actorBySession.TryGetValue(u.Id.ToString(), out var actor) ? actor : (Guid?)null)
                    ?? (u.EndShiftId is { } sid && ownerByShift.TryGetValue(sid, out var owner) ? owner : (Guid?)null),
                null, 0, 0, null)));
        }

        // 9. Refunded invoices of gaming sessions. A refunded session is never invoiced again, so the Admin is told here.
        // Always shown, whatever the range. The actor is the Admin who approved the refund; Amount is what went back.
        var refundedSessions = await _db.Sales.AsNoTracking()
            .Where(s => s.SessionId != null && s.Status == SaleStatus.Refunded)
            .SelectMany(s => s.Refunds.Select(r => new { SessionId = s.SessionId!.Value, r.Amount, r.ApprovedById, r.CreatedAt }))
            .OrderByDescending(r => r.CreatedAt).Take(MaxPerRule)
            .ToListAsync(cancellationToken);
        alerts.AddRange(refundedSessions.Select(r => new AlertDto(
            AlertTypes.RefundedSessionInvoice, "Warning", r.CreatedAt, "Session", r.SessionId, r.ApprovedById,
            null, r.Amount, 0, null)));

        // 9b. Cashier quick refunds: a refund approved by the same person who made the sale (the Admin path refunds other
        // people's invoices). Shown for the range so the Admin sees who refunded, what, and why.
        var refundedSales = await _db.Sales.AsNoTracking()
            .Include(s => s.Refunds).Include(s => s.Items)
            .Where(s => s.Status == SaleStatus.Refunded
                        && s.Refunds.Any(r => r.ApprovedById == s.CreatedById && r.CreatedAt >= rangeFrom && r.CreatedAt < rangeTo))
            .ToListAsync(cancellationToken);
        var staffRefunds = refundedSales
            .SelectMany(s => s.Refunds
                .Where(r => r.ApprovedById == s.CreatedById && r.CreatedAt >= rangeFrom && r.CreatedAt < rangeTo)
                .Select(r => new
                {
                    s.Id, s.InvoiceNumber, r.Amount, r.Reason, r.ApprovedById, r.CreatedAt,
                    Items = s.Items.Where(i => i.ItemType == SaleItemType.Product).Select(i => new { Description = i.DescriptionSnapshot, i.Quantity }).ToList()
                }))
            .OrderByDescending(r => r.CreatedAt).Take(MaxPerRule)
            .ToList();
        alerts.AddRange(staffRefunds.Select(r => new AlertDto(
            AlertTypes.StaffRefund, "Warning", r.CreatedAt, "Sale", r.Id, r.ApprovedById, null, r.Amount, 0,
            string.Join('\u2502', new[] { r.InvoiceNumber, string.Join('\u060C', r.Items.Select(i => $"{i.Description} ×{i.Quantity:0.##}")), r.Reason }))));

        // 10. Debts created by staff. Defaults (not settings yet): one debt of 200 or more, or more than 3 debts in one shift.
        var debts = await _db.Sales.AsNoTracking()
            .Where(s => s.DebtAmount > 0 && s.PaidAt != null && s.PaidAt >= rangeFrom && s.PaidAt < rangeTo)
            .OrderByDescending(s => s.PaidAt).Take(MaxPerRule)
            .Select(s => new { s.Id, s.InvoiceNumber, s.ShiftId, s.CreatedById, s.PaidAt, s.DebtAmount })
            .ToListAsync(cancellationToken);
        alerts.AddRange(debts.Where(d => d.DebtAmount >= DebtAlertAmount).Select(d => new AlertDto(
            AlertTypes.LargeDebt, Severity(d.DebtAmount, DebtAlertAmount), d.PaidAt!.Value, "Sale", d.Id, d.CreatedById, null,
            d.DebtAmount, DebtAlertAmount, d.InvoiceNumber)));
        alerts.AddRange(debts.GroupBy(d => new { d.ShiftId, d.CreatedById }).Where(g => g.Count() > DebtAlertCountPerShift).Select(g => new AlertDto(
            AlertTypes.ManyDebtsInShift, "Warning", g.Max(x => x.PaidAt)!.Value, "Shift", g.Key.ShiftId, g.Key.CreatedById, null,
            g.Count(), DebtAlertCountPerShift, null)));

        // 11. Live conditions the Admin must see (owner, 6 Dec 2026). Computed from current data, always shown, one line each,
        // and each disappears by itself when the cause is gone. No stored state.
        var nowLive = _time.GetUtcNow();

        // 11a. Low stock: one alert for all tracked, active products below their minimum (not one per product).
        var lowStock = await _db.Products.AsNoTracking()
            .Where(p => p.TrackStock && p.Status == ProductStatus.Active && p.StockQuantity < p.MinStock)
            .OrderBy(p => p.StockQuantity - p.MinStock)
            .Select(p => new { p.Name, p.UpdatedAt, p.CreatedAt })
            .ToListAsync(cancellationToken);
        if (lowStock.Count > 0)
            alerts.Add(new AlertDto(AlertTypes.LowStock, "Warning", lowStock.Max(p => p.UpdatedAt ?? p.CreatedAt), "Product", Guid.Empty,
                null, null, lowStock.Count, 0, string.Join('\u060C', lowStock.Take(3).Select(p => p.Name))));

        // 11b. A timed session that is still running past its chosen time. Billing is unchanged; this only tells the Admin.
        var timed = await _db.Sessions.AsNoTracking()
            .Include(s => s.Segments).ThenInclude(g => g.Pauses)
            .Where(s => s.Status == SessionStatus.Active && s.TimeLimitMinutes != null && !s.NeedsReview)
            .Take(MaxPerRule).ToListAsync(cancellationToken);
        var overDevices = timed.SelectMany(s => s.Segments.Where(g => g.EndedAt == null).Select(g => g.DeviceId)).Distinct().ToList();
        var overNames = await _db.Devices.AsNoTracking().Where(d => overDevices.Contains(d.Id)).ToDictionaryAsync(d => d.Id, d => d.Name, cancellationToken);
        foreach (var s in timed)
        {
            var over = (decimal)Math.Floor((s.GetTotalBillableDuration(nowLive) - TimeSpan.FromMinutes(s.TimeLimitMinutes!.Value)).TotalMinutes);
            if (over < 1)
                continue;
            var dev = s.Segments.Where(g => g.EndedAt == null).Select(g => (Guid?)g.DeviceId).FirstOrDefault();
            alerts.Add(new AlertDto(AlertTypes.SessionOverTime, "Warning", nowLive.AddMinutes(-(double)over), "Session", s.Id,
                null, null, over, s.TimeLimitMinutes!.Value, dev is { } id && overNames.TryGetValue(id, out var dn) ? dn : null));
        }

        // 11c. Drinks a cancelled session kept that nobody charged: one alert with their value. A drink with no price is not counted.
        var waiting = await (
                from i in _db.SessionItems.AsNoTracking()
                join p in _db.Products.AsNoTracking() on i.ProductId equals p.Id
                where i.RemovedAt == null && p.SalePrice > 0
                      && _db.Sessions.Any(s => s.Id == i.SessionId && s.Status == SessionStatus.Cancelled)
                select new { i.Quantity, p.SalePrice, i.CreatedAt })
            .ToListAsync(cancellationToken);
        if (waiting.Count > 0)
            alerts.Add(new AlertDto(AlertTypes.CancelledDrinksWaiting, "Warning", waiting.Max(w => w.CreatedAt), "SessionItem", Guid.Empty,
                null, null, waiting.Sum(w => w.Quantity * w.SalePrice), 0, waiting.Sum(w => w.Quantity).ToString("0")));

        return await AttachNamesAsync(alerts, cancellationToken);
    }

    internal const decimal DebtAlertAmount = 200m;
    internal const int DebtAlertCountPerShift = 3;

    private const string WithdrawalCategoryOther = "Other";

    /// <summary>Warning at the threshold, Critical at three times it.</summary>
    internal static string Severity(decimal value, decimal threshold)
        => threshold > 0 && value >= threshold * 3 ? "Critical" : "Warning";

    private async Task<IReadOnlyList<AlertDto>> AttachNamesAsync(List<AlertDto> alerts, CancellationToken cancellationToken)
    {
        var ids = alerts.Where(a => a.StaffUserId != null).Select(a => a.StaffUserId!.Value).Distinct().ToList();
        if (ids.Count == 0)
            return alerts;

        var names = await _db.Set<ApplicationUser>().AsNoTracking()
            .Where(u => ids.Contains(u.Id))
            .ToDictionaryAsync(u => u.Id, u => u.FullName, cancellationToken);
        return alerts.Select(a => a with
        {
            StaffName = a.StaffUserId is { } id && names.TryGetValue(id, out var n) ? n : null
        }).ToList();
    }
}
