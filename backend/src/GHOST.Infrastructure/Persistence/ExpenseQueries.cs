using GHOST.Application.Expenses;
using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace GHOST.Infrastructure.Persistence;

/// <summary>
/// Expense and salary reads. Every figure comes from the append-only rows: an expense or payment counts when it is not a
/// reversal, and a reversal counts as the negative of what it reverses.
/// </summary>
public sealed class ExpenseQueries : IExpenseQueries
{
    /// <summary>The headings the shop uses; the admin can also type a new one, which then joins this list.</summary>
    public static readonly IReadOnlyList<string> FixedCategories =
    [
        "مرتبات", "إيجار", "كهرباء ومياه", "صيانة وتصليح", "مستلزمات", "سلف", "أخرى"
    ];

    private readonly GHOSTDbContext _db;

    public ExpenseQueries(GHOSTDbContext db) => _db = db;

    public async Task<ExpensePage> ListAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken = default)
    {
        var rows = await _db.ExpenseEntries.AsNoTracking()
            .Where(e => e.PaidAt >= from && e.PaidAt < to)
            .OrderByDescending(e => e.PaidAt)
            .Select(e => new
            {
                e.Id,
                e.PaidAt,
                e.Category,
                e.Amount,
                e.Source,
                e.StaffUserId,
                e.Note,
                IsReversal = e.ReversalOfId != null
            })
            .Take(2000)
            .ToListAsync(cancellationToken);

        var staffIds = rows.Where(r => r.StaffUserId != null).Select(r => r.StaffUserId!.Value).Distinct().ToList();
        var names = await _db.Users.AsNoTracking()
            .Where(u => staffIds.Contains(u.Id))
            .Select(u => new { u.Id, u.FullName, u.UserName })
            .ToListAsync(cancellationToken);

        string? NameOf(Guid? id) => id is null
            ? null
            : names.FirstOrDefault(n => n.Id == id)?.FullName ?? names.FirstOrDefault(n => n.Id == id)?.UserName;

        var items = rows
            .Select(r => new ExpenseRow(
                r.Id,
                r.PaidAt,
                r.Category,
                r.IsReversal ? -r.Amount : r.Amount,
                r.Source == MoneySource.Drawer ? "Drawer" : "Outside",
                r.StaffUserId,
                NameOf(r.StaffUserId),
                r.Note,
                r.IsReversal))
            .ToList();

        var byCategory = items
            .GroupBy(i => i.Category)
            .Select(g => new ExpenseCategoryRow(g.Key, g.Count(i => !i.IsReversal), g.Sum(i => i.Amount)))
            .OrderByDescending(c => c.Amount)
            .ToList();

        return new ExpensePage(
            items,
            byCategory,
            items.Sum(i => i.Amount),
            items.Where(i => i.Source == "Drawer").Sum(i => i.Amount),
            items.Where(i => i.Source == "Outside").Sum(i => i.Amount));
    }

    public async Task<IReadOnlyList<string>> GetCategoriesAsync(CancellationToken cancellationToken = default)
    {
        var used = await _db.ExpenseEntries.AsNoTracking()
            .Select(e => e.Category)
            .Distinct()
            .ToListAsync(cancellationToken);

        return FixedCategories
            .Concat(used.Where(u => !FixedCategories.Contains(u)).OrderBy(u => u))
            .ToList();
    }

    public async Task<ConsumptionPage> GetConsumptionsAsync(DateTimeOffset from, DateTimeOffset to, Guid? staffUserId, CancellationToken cancellationToken = default)
    {
        // Only staff takes: goods a named person who is not staff took are a debt on that person, not a staff charge
        // (owner, 11 Dec 2026), so they never appear in the staff-consumption screen or its totals.
        var query = _db.StaffConsumptions.AsNoTracking().Where(c => c.TakenAt >= from && c.TakenAt < to && c.StaffUserId != null);
        if (staffUserId is { } id)
            query = query.Where(c => c.StaffUserId == id);

        var rows = await query.OrderByDescending(c => c.TakenAt).Take(1000).ToListAsync(cancellationToken);
        // The list is capped for the screen; the totals are money and come from the whole period. Summing the capped
        // page understated a busy month by every take past the thousandth, and the total is what the owner charges.
        var total = await query.SumAsync(c => c.ReversalOfId == null ? c.Amount : -c.Amount, cancellationToken);
        var totalCost = await query.SumAsync(c => c.ReversalOfId == null ? c.Cost : -c.Cost, cancellationToken);
        var staffIds = rows.Where(r => r.StaffUserId is not null).Select(r => r.StaffUserId!.Value).Distinct().ToList();
        var productIds = rows.Select(r => r.ProductId).Distinct().ToList();

        var staff = await _db.Users.AsNoTracking().Where(u => staffIds.Contains(u.Id))
            .Select(u => new { u.Id, u.FullName, u.UserName }).ToListAsync(cancellationToken);
        var products = await _db.Products.AsNoTracking().Where(p => productIds.Contains(p.Id))
            .Select(p => new { p.Id, p.Name }).ToListAsync(cancellationToken);

        var items = rows.Select(r => new ConsumptionRow(
            r.Id,
            r.TakenAt,
            r.StaffUserId,
            staff.FirstOrDefault(s => s.Id == r.StaffUserId)?.FullName ?? staff.FirstOrDefault(s => s.Id == r.StaffUserId)?.UserName ?? string.Empty,
            products.FirstOrDefault(p => p.Id == r.ProductId)?.Name ?? string.Empty,
            r.Quantity,
            r.UnitPrice,
            r.IsReversal ? -r.Amount : r.Amount,
            r.IsReversal,
            r.IsReversal ? -r.Cost : r.Cost)).ToList();

        return new ConsumptionPage(items, total, totalCost);
    }

    /// <summary>
    /// Everything each staff member took in the window, as two figures: the salary entries paid to them, and what else
    /// they took (advances, goods at the staff price, drawer advances). One rule, read by the salaries page and by the
    /// workers page through <see cref="TakenByStaffUserAsync"/>, so the same person and month cannot read two ways.
    /// </summary>
    private async Task<IReadOnlyDictionary<Guid, (decimal Paid, decimal Advances)>> StaffMoneyAsync(
        DateTimeOffset fromAt, DateTimeOffset toAt, CancellationToken cancellationToken)
    {
        // Staff only: a named person's take is a debt on them, never part of what a salary owes.
        var consumed = await _db.StaffConsumptions.AsNoTracking()
            .Where(c => c.TakenAt >= fromAt && c.TakenAt < toAt && c.StaffUserId != null)
            .GroupBy(c => c.StaffUserId!.Value)
            .Select(g => new { StaffUserId = g.Key, Amount = g.Sum(c => c.ReversalOfId == null ? c.Amount : -c.Amount) })
            .ToListAsync(cancellationToken);

        // S2: advances handed out of a shift drawer (cash Withdrawal, category Advance, beneficiary = the staff member).
        // An expense entry paid from the drawer writes an Expense row, never a Withdrawal, so nothing is counted twice.
        var drawerAdvances = await _db.CashTransactions.AsNoTracking()
            .Where(c => c.Type == CashTransactionType.Withdrawal && c.Category == "Advance" && c.BeneficiaryUserId != null
                        && c.CreatedAt >= fromAt && c.CreatedAt < toAt)
            .GroupBy(c => c.BeneficiaryUserId!.Value)
            .Select(g => new { StaffUserId = g.Key, Amount = g.Sum(c => c.Amount) })
            .ToListAsync(cancellationToken);

        // A salary payment belongs to the month it settles (owner, 12 Dec 2026: he pays after the work), and keeps the real
        // date it was paid on. Every other entry, and every advance, belongs to the month it was paid in.
        // The venue's month, not the UTC month: fromAt is the UTC instant the venue's first day began, which is the last
        // day of the month before it in UTC.
        var venueDay = GHOST.Application.Common.VenueClock.Today(fromAt);
        var month = new DateOnly(venueDay.Year, venueDay.Month, 1);
        var entries = await _db.ExpenseEntries.AsNoTracking()
            .Where(e => e.StaffUserId != null
                        && (e.SalaryMonth == month || (e.SalaryMonth == null && e.PaidAt >= fromAt && e.PaidAt < toAt)))
            .Select(e => new { e.StaffUserId, e.Category, e.Amount, IsReversal = e.ReversalOfId != null })
            .ToListAsync(cancellationToken);

        var users = entries.Select(e => e.StaffUserId!.Value)
            .Concat(consumed.Select(c => c.StaffUserId))
            .Concat(drawerAdvances.Select(d => d.StaffUserId))
            .Distinct();

        return users.ToDictionary(user => user, user =>
        {
            var mine = entries.Where(e => e.StaffUserId == user).ToList();
            var paid = mine.Where(e => e.Category == "مرتبات").Sum(e => e.IsReversal ? -e.Amount : e.Amount);
            var advances = mine.Where(e => e.Category == "سلف").Sum(e => e.IsReversal ? -e.Amount : e.Amount)
                + (consumed.FirstOrDefault(c => c.StaffUserId == user)?.Amount ?? 0m)
                + (drawerAdvances.FirstOrDefault(d => d.StaffUserId == user)?.Amount ?? 0m);
            return (paid, advances);
        });
    }

    /// <summary>Withdrawals the admin signed off on the person's worker card, by the staff account that card is linked to.</summary>
    private async Task<IReadOnlyDictionary<Guid, decimal>> WithdrawalsOnTheWorkerCardAsync(
        DateTimeOffset fromAt, DateTimeOffset toAt, CancellationToken cancellationToken)
        => (await _db.Workers.AsNoTracking()
                .Where(w => w.LinkedUserId != null)
                .Join(
                    _db.WorkerWithdrawals.AsNoTracking().Where(x => x.CreatedAt >= fromAt && x.CreatedAt < toAt),
                    w => w.Id,
                    x => x.WorkerId,
                    (w, x) => new { UserId = w.LinkedUserId!.Value, x.Amount, x.ReversalOfId })
                .GroupBy(x => x.UserId)
                .Select(g => new { StaffUserId = g.Key, Amount = g.Sum(x => x.ReversalOfId == null ? x.Amount : -x.Amount) })
                .ToListAsync(cancellationToken))
            .ToDictionary(x => x.StaffUserId, x => x.Amount);

    /// <summary>
    /// The wage on the worker card of each staff member, in force on a day. The salaries page reads it when no salary term
    /// exists, so a salary the admin set on the workers page is not invisible on the salaries page (and the other way
    /// round in WorkersHandler): one person, one salary, whichever of the two pages he set it on.
    /// </summary>
    private async Task<IReadOnlyDictionary<Guid, decimal>> WorkerCardWageByStaffUserAsync(
        DateOnly onDay, CancellationToken cancellationToken)
    {
        var rows = await _db.Workers.AsNoTracking()
            .Where(w => w.LinkedUserId != null)
            .Join(
                _db.WorkerWages.AsNoTracking().Where(x => x.EffectiveFrom <= onDay),
                w => w.Id,
                x => x.WorkerId,
                (w, x) => new { UserId = w.LinkedUserId!.Value, x.MonthlySalary, x.EffectiveFrom })
            .ToListAsync(cancellationToken);
        return rows
            .GroupBy(r => r.UserId)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(r => r.EffectiveFrom).First().MonthlySalary);
    }

    public async Task<IReadOnlyDictionary<Guid, decimal>> TakenByStaffUserAsync(
        DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken = default)
        => (await StaffMoneyAsync(from, to, cancellationToken))
            .ToDictionary(x => x.Key, x => x.Value.Paid + x.Value.Advances);

    public async Task<SalaryPage> GetSalariesAsync(DateOnly month, CancellationToken cancellationToken = default)
    {
        var from = new DateOnly(month.Year, month.Month, 1);
        var to = from.AddMonths(1);
        var lastDay = to.AddDays(-1);
        // The month is the venue's month: a UTC month put everything taken between midnight and the UTC offset on the
        // first into the month before it (00:30 in Cairo is still the previous day in UTC).
        var fromAt = GHOST.Application.Common.VenueClock.DayStart(from);
        var toAt = GHOST.Application.Common.VenueClock.DayStart(to);

        // Staff are the users in the Staff role; an inactive account still keeps its salary history.
        var staff = await (
                from u in _db.Users.AsNoTracking()
                join ur in _db.UserRoles on u.Id equals ur.UserId
                join r in _db.Roles on ur.RoleId equals r.Id
                where r.Name == "Staff"
                select new { u.Id, u.FullName, u.UserName })
            .Distinct()
            .ToListAsync(cancellationToken);

        var terms = await _db.StaffSalaryTerms.AsNoTracking()
            .Where(t => t.EffectiveFrom < to)
            .OrderByDescending(t => t.EffectiveFrom)
            .ToListAsync(cancellationToken);

        // The approved amount for this month, per person. It wins over the standing term and over the card wage below.
        var approvedMonths = await _db.StaffSalaryMonths.AsNoTracking()
            .Where(m => m.Month == from)
            .ToDictionaryAsync(m => m.StaffUserId, m => m.ApprovedAmount, cancellationToken);

        var money = await StaffMoneyAsync(fromAt, toAt, cancellationToken);
        var onTheCard = await WithdrawalsOnTheWorkerCardAsync(fromAt, toAt, cancellationToken);
        var cardWage = await WorkerCardWageByStaffUserAsync(lastDay, cancellationToken);

        // What the worked part of the month is worth. The salary is earned by open cashier hours, the same rule and the same
        // row of arithmetic the workers page uses (one shift is 12 hours, earned = salary / 30 x shifts), so the two screens
        // cannot answer differently about the same person. An open shift counts up to now; a shift belongs to the month it
        // was opened in.
        var now = GHOST.Domain.Common.GhostClock.UtcNow;
        var shifts = await _db.Shifts.AsNoTracking()
            .Where(s => s.OpenedAt >= fromAt && s.OpenedAt < toAt)
            .Select(s => new { s.StaffUserId, s.OpenedAt, s.ClosedAt })
            .ToListAsync(cancellationToken);
        var minutesByStaffUser = shifts
            .GroupBy(s => s.StaffUserId)
            .ToDictionary(g => g.Key,
                g => g.Sum(s => Math.Max(0m, (decimal)((s.ClosedAt ?? now) - s.OpenedAt).TotalMinutes)));

        // The day-rate route reads the same rows the workers page reads and answers through the same domain helpers
        // (WorkerPay.HasRateInRange / EarnedByAttendance / FirstDayRateFrom / Earned): a day is worth the rate in force on it.
        var cards = await _db.Workers.AsNoTracking().ToListAsync(cancellationToken);
        var rates = await _db.WorkerDayRates.AsNoTracking().Where(r => r.EffectiveFrom <= lastDay).ToListAsync(cancellationToken);
        var present = await _db.WorkerAttendance.AsNoTracking()
            .Where(a => a.Day >= from && a.Day < to && a.Status == WorkerAttendanceStatus.Present)
            .ToListAsync(cancellationToken);
        var daysEntered = await _db.WorkerMonthDays.AsNoTracking().Where(d => d.Month == from)
            .ToDictionaryAsync(d => d.WorkerId, d => d.DaysWorked, cancellationToken);
        var wageRows = await _db.WorkerWages.AsNoTracking().Where(w => w.EffectiveFrom <= lastDay).ToListAsync(cancellationToken);
        var withdrawnByWorker = (await _db.WorkerWithdrawals.AsNoTracking()
                .Where(x => x.CreatedAt >= fromAt && x.CreatedAt < toAt)
                .ToListAsync(cancellationToken))
            .GroupBy(x => x.WorkerId)
            .ToDictionary(g => g.Key, g => g.Sum(x => x.ReversalOfId == null ? x.Amount : -x.Amount));

        decimal? WageOn(Guid workerId, DateOnly day) => wageRows
            .Where(w => w.WorkerId == workerId && w.EffectiveFrom <= day)
            .OrderByDescending(w => w.EffectiveFrom)
            .Select(w => (decimal?)w.MonthlySalary)
            .FirstOrDefault();

        // Owner, 12 Dec 2026: the day-rate account is separate from the monthly one. The one thing still open is what the
        // days before a day rate started are worth in the same month; one setting answers it and the default keeps today's
        // behaviour, so his answer flips the figure without touching this code.
        var rawPayBeforeRate = await _db.SystemSettings.AsNoTracking()
            .Where(x => x.Key == GHOST.Application.Settings.SettingsCatalog.PayDaysBeforeDayRate)
            .Select(x => x.Value)
            .FirstOrDefaultAsync(cancellationToken);
        var payDaysBeforeRate = rawPayBeforeRate is null || !decimal.TryParse(rawPayBeforeRate, out var parsedFlag) || parsedFlag != 0m;

        // One person's month when any day of it is on a day rate: the attended days at the rate in force on each, plus what
        // the days before the first rate earned. Null when the month is not a day-rate month for that card.
        (decimal Monthly, decimal Due)? DayRateMonth(GHOST.Domain.Entities.Worker card)
        {
            if (!GHOST.Domain.Common.WorkerPay.HasRateInRange(rates, card.Id, from, lastDay)) return null;
            var dayEarned = GHOST.Domain.Common.WorkerPay.EarnedByAttendance(rates, present, card.Id);
            var salaryEarned = 0m;
            decimal? salaryMonthly = null;
            if (payDaysBeforeRate && GHOST.Domain.Common.WorkerPay.FirstDayRateFrom(rates, card.Id) is { } started && started > from)
            {
                // A cashier's salary is usually set on the salaries page, not on the worker card, so the card wage alone
                // answered null and the days before the rate earned nothing. Read the month row and the term too.
                salaryMonthly = WageOn(card.Id, started.AddDays(-1))
                    ?? (card.LinkedUserId is { } onTheSalaryPage
                        ? (approvedMonths.TryGetValue(onTheSalaryPage, out var approvedForTheMonth)
                            ? approvedForTheMonth
                            : terms.FirstOrDefault(t => t.StaffUserId == onTheSalaryPage)?.MonthlyAmount)
                        : null);
                if (salaryMonthly is { } monthly)
                {
                    if (card.LinkedUserId is { } account)
                    {
                        // A cashier earns by open hours, so only the hours before the switch belong to the salary.
                        var startedAt = GHOST.Application.Common.VenueClock.DayStart(started);
                        var beforeMinutes = shifts
                            .Where(s => s.StaffUserId == account && s.OpenedAt < startedAt)
                            .Sum(s => Math.Max(0m, (decimal)((s.ClosedAt ?? now) - s.OpenedAt).TotalMinutes));
                        salaryEarned = GHOST.Domain.Common.WorkerPay.Earned(monthly, GHOST.Domain.Common.WorkerPay.Shifts(beforeMinutes));
                    }
                    else
                    {
                        // A helper's days are the admin's own count for the month, but the salary covers only the days
                        // before the switch (the workers page draws the same line, for the same reason).
                        var daysBeforeSwitch = started.DayNumber - from.DayNumber;
                        salaryEarned = GHOST.Domain.Common.WorkerPay.Earned(monthly,
                            Math.Min(daysEntered.GetValueOrDefault(card.Id), daysBeforeSwitch));
                    }
                }
            }
            return (salaryMonthly ?? 0m, decimal.Round(salaryEarned + dayEarned, 2, MidpointRounding.AwayFromZero));
        }

        var items = new List<SalaryRow>();
        foreach (var s in staff)
        {
            var card = cards.FirstOrDefault(w => w.LinkedUserId == s.Id);
            // The approved amount: the month's own row first, then the standing salary term, then the wage on the person's
            // worker card, which is where the workers page sets it (owner, 12 Dec 2026: the month figure is the approved one).
            var hasMonthRow = approvedMonths.TryGetValue(s.Id, out var approvedForMonth);
            var monthly = hasMonthRow
                ? approvedForMonth
                : terms.FirstOrDefault(t => t.StaffUserId == s.Id)?.MonthlyAmount ?? cardWage.GetValueOrDefault(s.Id);
            var took = money.TryGetValue(s.Id, out var found) ? found : (Paid: 0m, Advances: 0m);
            // What the person took: advances, goods at the staff price, drawer advances, and anything signed off on their
            // worker card. The workers page reads the same rows, so the two screens cannot disagree about a month.
            var advances = took.Advances + onTheCard.GetValueOrDefault(s.Id);
            var byDay = card is null ? null : DayRateMonth(card);
            // A day-rate month has no monthly figure of its own: what the day rate pays for the days worked IS the approved
            // amount, unless the admin set a month row of his own. That keeps a day-rate person from showing a monthly
            // salary they are no longer paid on.
            if (byDay is { } dayRateMonth && !hasMonthRow) monthly = dayRateMonth.Due;
            var due = byDay?.Due
                ?? GHOST.Domain.Common.WorkerPay.Earned(monthly, GHOST.Domain.Common.WorkerPay.Shifts(minutesByStaffUser.GetValueOrDefault(s.Id)));
            // Remaining is the approved amount minus what was paid minus the deductions (owner, 12 Dec 2026). The due is
            // shown beside it as the work's own figure and never decides the money.
            var takenTotal = took.Paid + advances;
            items.Add(new SalaryRow(
                s.Id,
                card?.Id,
                s.FullName ?? s.UserName ?? string.Empty,
                monthly,
                due,
                took.Paid,
                advances,
                decimal.Round(monthly - takenTotal, 2, MidpointRounding.AwayFromZero),
                decimal.Round(Math.Max(0m, takenTotal - monthly), 2, MidpointRounding.AwayFromZero)));
        }

        // A person on the cards with no staff account of their own earns on this page the same way the workers page pays
        // them: the day-rate route, or the admin's own day count against the wage on the card. Without these rows the
        // page's totals were short by everyone the workers page pays by the day.
        foreach (var card in cards.Where(w => w.IsActive && !staff.Any(s => s.Id == w.LinkedUserId)))
        {
            var byDay = DayRateMonth(card);
            decimal monthly;
            decimal due;
            if (byDay is { } day)
            {
                // The day rate is the agreement for a day-rate month, so what it pays for the days worked is the approved
                // amount (owner, 12 Dec 2026). A helper has no month row: nobody sets one for a person with no account.
                monthly = day.Due;
                due = day.Due;
            }
            else
            {
                monthly = WageOn(card.Id, lastDay) ?? 0m;
                due = GHOST.Domain.Common.WorkerPay.Earned(monthly, daysEntered.GetValueOrDefault(card.Id));
            }
            var advances = withdrawnByWorker.GetValueOrDefault(card.Id);
            if (monthly == 0m && due == 0m && advances == 0m) continue;
            items.Add(new SalaryRow(
                null,
                card.Id,
                card.Name,
                monthly,
                due,
                0m,
                advances,
                decimal.Round(monthly - advances, 2, MidpointRounding.AwayFromZero),
                decimal.Round(Math.Max(0m, advances - monthly), 2, MidpointRounding.AwayFromZero)));
        }

        items = items.OrderBy(r => r.Name).ToList();
        return new SalaryPage(from, to, items, items.Sum(i => i.MonthlyAmount), items.Sum(i => i.Due), items.Sum(i => i.Paid), items.Sum(i => i.Remaining));
    }
}
