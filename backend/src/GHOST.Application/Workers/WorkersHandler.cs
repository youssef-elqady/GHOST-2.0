using System.Text.Json;
using GHOST.Application.Abstractions.Auditing;
using GHOST.Application.Abstractions.Persistence;
using GHOST.Application.Common.Exceptions;
using GHOST.Application.Common.Result;
using GHOST.Domain.Common;
using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Domain.Exceptions;

namespace GHOST.Application.Workers;

public sealed record WorkerDto(Guid Id, string Name);
public sealed record MyWorkerWithdrawalDto(Guid Id, string WorkerName, decimal Amount, string? Note, DateTimeOffset CreatedAt);
/// <summary>
/// One person's month. <paramref name="Earned"/> is the whole month: the salary part for the days before a day rate started
/// plus the attended days at their rate (review P1-2: the part before the switch used to disappear silently).
/// </summary>
/// <summary>
/// One person's money for the month. HasOpenShift and OpenShiftStartedAt are display only (owner, 4 Dec 2026): a shift left
/// open keeps earning with no cap, so the admin must be able to see that the figure is still growing and since when.
/// They never take part in Earned, Balance or any other number here.
/// </summary>
public sealed record WorkerBalanceDto(Guid WorkerId, string Name, decimal? MonthlySalary, decimal HoursOpen, decimal Shifts, bool ShiftsFromCashier, decimal Earned, decimal Withdrawn, decimal Balance, bool IsStaffAccount = false, decimal? DayRate = null, decimal DaysPresent = 0, decimal SalaryEarned = 0, decimal DayEarned = 0, decimal? SalaryMonthly = null, bool HasOpenShift = false, DateTimeOffset? OpenShiftStartedAt = null, Guid? LinkedUserId = null);
public sealed record WorkerWithdrawalRowDto(Guid Id, decimal Amount, string? Note, string? Reason, DateTimeOffset CreatedAt, string? CashierName, bool IsReversal, bool IsReversed);
public sealed record RecordWorkerWithdrawalCommand(Guid WorkerId, decimal Amount, Guid StaffUserId, string? Note, string? IdempotencyKey);

public interface IWorkerStore
{
    Task<IReadOnlyList<Worker>> ListActiveAsync(CancellationToken cancellationToken = default);
    Task<bool> UserExistsAsync(Guid userId, CancellationToken cancellationToken = default);
    Task<bool> UserAlreadyLinkedAsync(Guid userId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<WorkerWithdrawalRowDto>> ListForWorkerAsync(Guid workerId, DateTimeOffset fromInclusive, DateTimeOffset toExclusive, CancellationToken cancellationToken = default);
    Task<Worker?> GetAsync(Guid id, CancellationToken cancellationToken = default);
    Task<Worker?> FindByNormalizedNameAsync(string normalizedName, CancellationToken cancellationToken = default);
    Task AddAsync(Worker worker, CancellationToken cancellationToken = default);
    Task<WorkerWithdrawal?> GetWithdrawalByKeyAsync(Guid userId, string key, CancellationToken cancellationToken = default);
    Task<WorkerWithdrawal?> GetWithdrawalAsync(Guid id, CancellationToken cancellationToken = default);
    Task<bool> IsReversedAsync(Guid withdrawalId, CancellationToken cancellationToken = default);
    Task AddWithdrawalAsync(WorkerWithdrawal withdrawal, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<MyWorkerWithdrawalDto>> ListForShiftByUserAsync(Guid shiftId, Guid userId, CancellationToken cancellationToken = default);
    Task<WorkerWage?> GetWageInForceAsync(Guid workerId, DateOnly onDay, CancellationToken cancellationToken = default);
    Task<WorkerWage?> GetWageStartingAsync(Guid workerId, DateOnly from, CancellationToken cancellationToken = default);
    Task AddWageAsync(WorkerWage wage, CancellationToken cancellationToken = default);
    Task<WorkerMonthDays?> GetDaysAsync(Guid workerId, DateOnly month, CancellationToken cancellationToken = default);
    Task AddDaysAsync(WorkerMonthDays days, CancellationToken cancellationToken = default);
    Task<IReadOnlyDictionary<Guid, decimal>> WithdrawnByWorkerAsync(DateTimeOffset fromInclusive, DateTimeOffset toExclusive, CancellationToken cancellationToken = default);
    Task<IReadOnlyDictionary<Guid, decimal>> DaysByWorkerAsync(DateOnly month, CancellationToken cancellationToken = default);
    /// <summary>Open minutes of every user's shifts opened in the range (an open shift counts up to now).</summary>
    Task<IReadOnlyDictionary<Guid, decimal>> ShiftMinutesByUserAsync(DateTimeOffset fromInclusive, DateTimeOffset toExclusive, DateTimeOffset now, CancellationToken cancellationToken = default);
}

/// <summary>
/// Workers who take cash from the drawer (cleaners). Staff record a withdrawal and it leaves the staff member's own open shift drawer.
/// Only the admin sees wages, days and balances. Balance = earned - everything the person took in the month: cash
/// withdrawals on their card, salary and advance entries, goods taken at the staff price, and drawer advances. That is
/// the same figure the salaries page subtracts, so the two screens cannot report a different month for one person. Earned = monthly salary / 30 x shifts; a shift = 12 open cashier hours (staff accounts), or the admin-entered days for helpers without an account.
/// </summary>
public sealed class WorkersHandler
{
    public const int MaxClientKeyLength = WorkerWithdrawal.MaxIdempotencyKeyLength;

    private readonly IWorkerStore _workers;
    private readonly IShiftRepository _shifts;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IAuditTrail _audit;
    private readonly IAttendanceStore _attendance;
    private readonly GHOST.Application.Expenses.IExpenseQueries _expenses;

    public WorkersHandler(IWorkerStore workers, IShiftRepository shifts, IUnitOfWork unitOfWork, IAuditTrail audit, IAttendanceStore attendance,
        GHOST.Application.Expenses.IExpenseQueries expenses)
    {
        _workers = workers;
        _shifts = shifts;
        _unitOfWork = unitOfWork;
        _audit = audit;
        _attendance = attendance;
        _expenses = expenses;
    }

    public async Task<Result<WorkerDto>> RenameAsync(Guid workerId, string? name, Guid actorUserId, CancellationToken cancellationToken = default)
    {
        if (actorUserId == Guid.Empty)
            return Result<WorkerDto>.Failure("The acting user is required.");
        var worker = await _workers.GetAsync(workerId, cancellationToken);
        if (worker is null)
            return Result<WorkerDto>.Failure("The worker was not found.");
        try
        {
            worker.Rename(name);
            _audit.Record(actorUserId, "Worker.Renamed", "Worker", worker.Id.ToString(), JsonSerializer.Serialize(new { worker.Name }));
            await _unitOfWork.SaveChangesAsync(cancellationToken);
            return Result<WorkerDto>.Success(new WorkerDto(worker.Id, worker.Name));
        }
        catch (BusinessRuleValidationException ex) { return Result<WorkerDto>.Failure(ex.Message); }
        catch (PersistenceConflictException ex) { return Result<WorkerDto>.Failure(ex.Message); }
    }

    public async Task<IReadOnlyList<WorkerDto>> ListAsync(CancellationToken cancellationToken = default)
        => (await _workers.ListActiveAsync(cancellationToken)).Select(w => new WorkerDto(w.Id, w.Name)).ToList();

    public async Task<Result<WorkerDto>> CreateAsync(string? name, Guid? linkedUserId, Guid actorUserId, CancellationToken cancellationToken = default)
    {
        if (actorUserId == Guid.Empty)
            return Result<WorkerDto>.Failure("The acting user is required.");
        Worker candidate;
        if (linkedUserId is { } linked)
        {
            if (!await _workers.UserExistsAsync(linked, cancellationToken))
                return Result<WorkerDto>.Failure("The linked staff account was not found.");
            if (await _workers.UserAlreadyLinkedAsync(linked, cancellationToken))
                return Result<WorkerDto>.Failure("This staff account is already linked to a person.");
        }
        try { candidate = Worker.Create(name, actorUserId, linkedUserId); }
        catch (BusinessRuleValidationException ex) { return Result<WorkerDto>.Failure(ex.Message); }
        if (await _workers.FindByNormalizedNameAsync(candidate.NormalizedName, cancellationToken) is { } existing)
        {
            if (existing.IsActive)
                return Result<WorkerDto>.Success(new WorkerDto(existing.Id, existing.Name));
            // The name is unique even for a hidden person, so the same name brings them back instead of failing.
            var hidden = await _workers.GetAsync(existing.Id, cancellationToken);
            if (hidden is null)
                return Result<WorkerDto>.Failure("Worker was not found.");
            hidden.Reactivate();
            _audit.Record(actorUserId, "Worker.Reactivated", "Worker", hidden.Id.ToString(), JsonSerializer.Serialize(new { hidden.Name }));
            await _unitOfWork.SaveChangesAsync(cancellationToken);
            return Result<WorkerDto>.Success(new WorkerDto(hidden.Id, hidden.Name));
        }
        try
        {
            await _workers.AddAsync(candidate, cancellationToken);
            _audit.Record(actorUserId, "Worker.Created", "Worker", candidate.Id.ToString(), JsonSerializer.Serialize(new { candidate.Name }));
            await _unitOfWork.SaveChangesAsync(cancellationToken);
        }
        catch (PersistenceConflictException)
        {
            if (await _workers.FindByNormalizedNameAsync(candidate.NormalizedName, cancellationToken) is { } winner)
                return Result<WorkerDto>.Success(new WorkerDto(winner.Id, winner.Name));
            return Result<WorkerDto>.Failure("The worker could not be saved. Try again.");
        }
        return Result<WorkerDto>.Success(new WorkerDto(candidate.Id, candidate.Name));
    }

    /// <summary>Admin only. Hides a person from every list and from new withdrawals. History is kept. Not allowed for a cashier account.</summary>
    public async Task<Result<bool>> DeactivateAsync(Guid workerId, Guid adminUserId, CancellationToken cancellationToken = default)
    {
        if (adminUserId == Guid.Empty)
            return Result<bool>.Failure("The acting user is required.");
        var worker = await _workers.GetAsync(workerId, cancellationToken);
        if (worker is null || !worker.IsActive)
            return Result<bool>.Failure("Worker was not found.");
        try { worker.Deactivate(); }
        catch (BusinessRuleValidationException ex) { return Result<bool>.Failure(ex.Message); }
        _audit.Record(adminUserId, "Worker.Deactivated", "Worker", worker.Id.ToString(), JsonSerializer.Serialize(new { worker.Name }));
        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return Result<bool>.Success(true);
    }

    public async Task<Result<MyWorkerWithdrawalDto>> RecordWithdrawalAsync(RecordWorkerWithdrawalCommand command, CancellationToken cancellationToken = default)
    {
        if (command.StaffUserId == Guid.Empty)
            return Result<MyWorkerWithdrawalDto>.Failure("The acting user is required.");
        if (command.Amount <= 0 || decimal.Round(command.Amount, 2) != command.Amount)
            return Result<MyWorkerWithdrawalDto>.Failure("The amount must be greater than zero with at most two decimal places.");
        var key = string.IsNullOrWhiteSpace(command.IdempotencyKey) ? null : command.IdempotencyKey.Trim();
        if (key is { Length: > MaxClientKeyLength })
            return Result<MyWorkerWithdrawalDto>.Failure($"The idempotency key cannot exceed {MaxClientKeyLength} characters.");

        var worker = await _workers.GetAsync(command.WorkerId, cancellationToken);
        if (worker is null || !worker.IsActive)
            return Result<MyWorkerWithdrawalDto>.Failure("Worker was not found.");

        if (key is not null && await _workers.GetWithdrawalByKeyAsync(command.StaffUserId, key, cancellationToken) is { } already)
        {
            // The same tap sent twice: return the original entry, record nothing again. A key reused for something else is refused.
            if (already.WorkerId != command.WorkerId || already.Amount != command.Amount)
                return Result<MyWorkerWithdrawalDto>.Failure("This idempotency key was already used for a different withdrawal.");
            return Result<MyWorkerWithdrawalDto>.Success(new MyWorkerWithdrawalDto(already.Id, worker.Name, already.Amount, already.Note, already.CreatedAt));
        }

        var mine = await _shifts.GetOpenShiftsForUserWithCashAsync(command.StaffUserId, cancellationToken);
        if (mine.Count != 1)
            return Result<MyWorkerWithdrawalDto>.Failure("A withdrawal comes out of your drawer and needs exactly one open shift of yours. Open your shift first.");
        var shift = mine[0];

        try
        {
            var sourceId = Guid.NewGuid();
            // Refused by the shift itself when the drawer does not hold enough cash (existing rule for every outgoing movement).
            var movement = shift.RecordCash(
                CashTransactionType.Withdrawal,
                CashDirection.Out,
                command.Amount,
                command.StaffUserId,
                reason: $"سحب عامل: {worker.Name}",
                category: "WorkerWithdrawal",
                sourceType: nameof(WorkerWithdrawal),
                sourceId: sourceId,
                idempotencyKey: $"worker-withdrawal:{sourceId}");
            var withdrawal = WorkerWithdrawal.Record(worker.Id, command.Amount, shift.Id, movement.Id, command.StaffUserId, command.Note, key);
            await _workers.AddWithdrawalAsync(withdrawal, cancellationToken);
            _audit.Record(command.StaffUserId, "Worker.WithdrawalRecorded", "Worker", worker.Id.ToString(),
                JsonSerializer.Serialize(new { worker = worker.Name, amount = command.Amount, shiftId = shift.Id }));
            await _unitOfWork.SaveChangesAsync(cancellationToken);
            return Result<MyWorkerWithdrawalDto>.Success(new MyWorkerWithdrawalDto(withdrawal.Id, worker.Name, withdrawal.Amount, withdrawal.Note, withdrawal.CreatedAt));
        }
        catch (BusinessRuleValidationException ex)
        {
            return Result<MyWorkerWithdrawalDto>.Failure(ex.Message);
        }
        catch (PersistenceConflictException)
        {
            return Result<MyWorkerWithdrawalDto>.Failure("This withdrawal conflicts with an existing record. Refresh and try again.");
        }
    }

    /// <summary>
    /// Admin only. Undoes one withdrawal with a reason: the cash goes back into the drawer of the original shift when that shift is
    /// still open, otherwise into the one open shift. Appends a reversal row; the original stays as it was.
    /// </summary>
    public async Task<Result<bool>> ReverseWithdrawalAsync(Guid withdrawalId, string? reason, Guid adminUserId, CancellationToken cancellationToken = default)
    {
        if (adminUserId == Guid.Empty)
            return Result<bool>.Failure("The acting user is required.");
        if (string.IsNullOrWhiteSpace(reason))
            return Result<bool>.Failure("A reason is required to reverse a withdrawal.");
        var original = await _workers.GetWithdrawalAsync(withdrawalId, cancellationToken);
        if (original is null || original.ReversalOfId is not null)
            return Result<bool>.Failure("Withdrawal was not found.");
        if (await _workers.IsReversedAsync(withdrawalId, cancellationToken))
            return Result<bool>.Failure("This withdrawal was already reversed.");

        var originalShift = await _shifts.GetWithCashAsync(original.ShiftId, cancellationToken);
        Shift? target = originalShift is { Status: ShiftStatus.Open } ? originalShift : null;
        if (target is null)
        {
            var open = await _shifts.GetOpenShiftsWithCashAsync(cancellationToken);
            if (open.Count != 1)
                return Result<bool>.Failure("The original shift is closed and there is not exactly one open shift to take the cash back. Open a shift first.");
            target = open[0];
        }

        try
        {
            var sourceId = Guid.NewGuid();
            var worker = await _workers.GetAsync(original.WorkerId, cancellationToken);
            var movement = target.RecordCash(
                CashTransactionType.Adjustment,
                CashDirection.In,
                original.Amount,
                adminUserId,
                reason: $"إلغاء سحب عامل: {worker?.Name} - {reason.Trim()}",
                category: "WorkerWithdrawalReversal",
                sourceType: nameof(WorkerWithdrawal),
                sourceId: sourceId,
                idempotencyKey: $"worker-withdrawal-reversal:{original.Id}");
            var row = WorkerWithdrawal.Reverse(original, target.Id, movement.Id, adminUserId, reason);
            await _workers.AddWithdrawalAsync(row, cancellationToken);
            _audit.Record(adminUserId, "Worker.WithdrawalReversed", "Worker", original.WorkerId.ToString(),
                JsonSerializer.Serialize(new { withdrawalId = original.Id, amount = original.Amount, shiftId = target.Id, reason = reason.Trim() }));
            await _unitOfWork.SaveChangesAsync(cancellationToken);
        }
        catch (BusinessRuleValidationException ex) { return Result<bool>.Failure(ex.Message); }
        catch (PersistenceConflictException) { return Result<bool>.Failure("This withdrawal was already reversed or the drawer changed. Refresh and try again."); }
        return Result<bool>.Success(true);
    }

    /// <summary>The caller's own entries in the caller's open shift. Nothing about wages, balances or other people's entries.</summary>
    public async Task<IReadOnlyList<MyWorkerWithdrawalDto>> ListMineAsync(Guid staffUserId, CancellationToken cancellationToken = default)
    {
        var mine = await _shifts.GetOpenShiftsForUserWithCashAsync(staffUserId, cancellationToken);
        if (mine.Count != 1) return [];
        return await _workers.ListForShiftByUserAsync(mine[0].Id, staffUserId, cancellationToken);
    }

    public async Task<Result<IReadOnlyList<WorkerBalanceDto>>> BalancesAsync(string? month, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        var zone = GHOST.Application.Reports.ReportDays.Cairo();
        if (!TryMonth(month, GHOST.Application.Reports.ReportDays.LocalDay(now, zone), out var first))
            return Result<IReadOnlyList<WorkerBalanceDto>>.Failure("The month must look like 2026-12.");
        var next = first.AddMonths(1);
        var from = new DateTimeOffset(first.ToDateTime(TimeOnly.MinValue), zone.GetUtcOffset(first.ToDateTime(TimeOnly.MinValue)));
        var to = new DateTimeOffset(next.ToDateTime(TimeOnly.MinValue), zone.GetUtcOffset(next.ToDateTime(TimeOnly.MinValue)));
        var withdrawn = await _workers.WithdrawnByWorkerAsync(from, to, cancellationToken);
        // The same money the salaries page counts for that person: salary entries, advances, staff takes and drawer
        // advances. Without it the two screens answered -5,030 and 0 for the same person in the same month.
        var staffTaken = await _expenses.TakenByStaffUserAsync(from, to, cancellationToken);
        var days = await _workers.DaysByWorkerAsync(first, cancellationToken);
        var minutes = await _workers.ShiftMinutesByUserAsync(from, to, now, cancellationToken);
        // Display only: which of these people has a shift open right now, and since when. Read once for the whole page.
        var openSince = (await _shifts.GetOpenShiftsWithCashAsync(cancellationToken))
            .GroupBy(shift => shift.StaffUserId)
            .ToDictionary(group => group.Key, group => (DateTimeOffset?)group.Min(shift => shift.OpenedAt));
        // A day-rate worker earns by attendance, each present day at the rate in force on that day (owner, 4 Dec 2026).
        // The salary the salaries page shows for this month. Read here so a person cannot show 3000 there and nothing on
        // the worker card, and the figure the card pays out is the figure it shows.
        var salariesByStaffUser = (await _expenses.GetSalariesAsync(first, cancellationToken)).Items
            .Where(row => row.StaffUserId is not null)
            .ToDictionary(row => row.StaffUserId!.Value, row => row.MonthlyAmount);
        var dayRates = await _attendance.DayRatesAsync(next.AddDays(-1), cancellationToken);
        var present = (await _attendance.AttendanceAsync(first, next, cancellationToken)).Where(a => a.IsPresent).ToArray();
        var rows = new List<WorkerBalanceDto>();
        foreach (var w in await _workers.ListActiveAsync(cancellationToken))
        {
            // A rate that ends during the month still pays the days it covered (owner, 7 Dec 2026: a day rate can end), so
            // the month stays a day-rate month while any of its days is on a rate, and the card shows the last of them.
            var monthRates = dayRates
                .Where(r => r.WorkerId == w.Id && r.EffectiveFrom <= next.AddDays(-1) && (r.EndsOn is null || r.EndsOn >= first))
                .OrderBy(r => r.EffectiveFrom)
                .ToArray();
            var dayRate = monthRates.Length == 0
                ? (decimal?)null
                : WorkerPay.RateOn(dayRates, w.Id, next.AddDays(-1)) ?? monthRates[^1].DailyRate;
            if (dayRate is { } rate)
            {
                var hisDays = present.Where(a => a.WorkerId == w.Id).ToArray();
                var dayEarned = WorkerPay.EarnedByAttendance(dayRates, hisDays, w.Id);
                // A day rate that started in the middle of the month does not erase the salary the person earned before it:
                // the salary part is paid for the days up to the day before the first rate, the day rate from that day on.
                var firstRate = WorkerPay.FirstDayRateFrom(dayRates, w.Id);
                var salaryEarned = 0m;
                decimal? salaryMonthly = null;
                if (firstRate is { } started && started > first)
                {
                    var wageBeforeRate = await _workers.GetWageInForceAsync(w.Id, started.AddDays(-1), cancellationToken);
                    salaryMonthly = wageBeforeRate?.MonthlySalary;
                    if (salaryMonthly is { } monthly)
                    {
                        if (w.LinkedUserId is { } account)
                        {
                            // A cashier earns by open hours, so only the hours before the switch belong to the salary.
                            var upto = new DateTimeOffset(started.ToDateTime(TimeOnly.MinValue), zone.GetUtcOffset(started.ToDateTime(TimeOnly.MinValue)));
                            var beforeMinutes = (await _workers.ShiftMinutesByUserAsync(from, upto, now, cancellationToken)).GetValueOrDefault(account);
                            salaryEarned = WorkerPay.Earned(monthly, WorkerPay.Shifts(beforeMinutes));
                        }
                        else
                        {
                            // A helper's days are the admin's own count for the month, but the salary can only cover the days
                            // before the switch (review P1-4): a count that includes the day-rate days used to pay those days
                            // twice (wage 3000, 30 days, rate 70 from the 15th, 10 attended days answered 3700 for December).
                            var daysBeforeSwitch = started.DayNumber - first.DayNumber;
                            salaryEarned = WorkerPay.Earned(monthly, Math.Min(days.GetValueOrDefault(w.Id), daysBeforeSwitch));
                        }
                    }
                }
                var earnedByDay = decimal.Round(salaryEarned + dayEarned, 2, MidpointRounding.AwayFromZero);
                var takenByDay = withdrawn.GetValueOrDefault(w.Id)
                    + (w.LinkedUserId is { } dayUser ? staffTaken.GetValueOrDefault(dayUser) : 0m);
                var dayAccount = w.LinkedUserId is { } linkedDayAccount ? openSince.GetValueOrDefault(linkedDayAccount) : null;
                rows.Add(new WorkerBalanceDto(w.Id, w.Name, salaryMonthly, 0m, hisDays.Length, false, earnedByDay, takenByDay, earnedByDay - takenByDay,
                    w.LinkedUserId is not null, rate, hisDays.Length, salaryEarned, dayEarned, salaryMonthly,
                    dayAccount is not null, dayAccount, w.LinkedUserId));
                continue;
            }
            // ASSUMPTION: the salary in force on the last day of the month applies to the whole month.
            var wage = await _workers.GetWageInForceAsync(w.Id, next.AddDays(-1), cancellationToken);
            decimal? cardSalary = wage?.MonthlySalary;
            if (cardSalary is null && w.LinkedUserId is { } linkedForSalary
                && salariesByStaffUser.TryGetValue(linkedForSalary, out var onTheSalaryPage))
                cardSalary = onTheSalaryPage;
            var fromCashier = w.LinkedUserId is not null;
            var mins = fromCashier ? minutes.GetValueOrDefault(w.LinkedUserId!.Value) : 0m;
            var shifts = fromCashier ? WorkerPay.Shifts(mins) : days.GetValueOrDefault(w.Id); // helpers: admin-entered days count as shifts
            var earned = WorkerPay.Earned(cardSalary ?? 0m, shifts);
            var taken = withdrawn.GetValueOrDefault(w.Id)
                + (w.LinkedUserId is { } linkedUser ? staffTaken.GetValueOrDefault(linkedUser) : 0m);
            var cashierOpenSince = w.LinkedUserId is { } linkedAccount ? openSince.GetValueOrDefault(linkedAccount) : null;
            rows.Add(new WorkerBalanceDto(w.Id, w.Name, cardSalary, WorkerPay.Hours(mins), shifts, fromCashier, earned, taken, earned - taken, fromCashier,
                HasOpenShift: cashierOpenSince is not null, OpenShiftStartedAt: cashierOpenSince, LinkedUserId: w.LinkedUserId));
        }
        return Result<IReadOnlyList<WorkerBalanceDto>>.Success(rows);
    }

    /// <summary>Admin only. Every entry of one person in a month, reversals included, so the page adds up to the balance.</summary>
    public async Task<Result<IReadOnlyList<WorkerWithdrawalRowDto>>> ListForWorkerAsync(Guid workerId, string? month, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        var zone = GHOST.Application.Reports.ReportDays.Cairo();
        if (!TryMonth(month, GHOST.Application.Reports.ReportDays.LocalDay(now, zone), out var first))
            return Result<IReadOnlyList<WorkerWithdrawalRowDto>>.Failure("The month must look like 2026-12.");
        if (await _workers.GetAsync(workerId, cancellationToken) is null)
            return Result<IReadOnlyList<WorkerWithdrawalRowDto>>.Failure("Worker was not found.");
        var next = first.AddMonths(1);
        var from = new DateTimeOffset(first.ToDateTime(TimeOnly.MinValue), zone.GetUtcOffset(first.ToDateTime(TimeOnly.MinValue)));
        var to = new DateTimeOffset(next.ToDateTime(TimeOnly.MinValue), zone.GetUtcOffset(next.ToDateTime(TimeOnly.MinValue)));
        return Result<IReadOnlyList<WorkerWithdrawalRowDto>>.Success(await _workers.ListForWorkerAsync(workerId, from, to, cancellationToken));
    }

    public async Task<Result<bool>> SetWageAsync(Guid workerId, decimal monthlySalary, string? effectiveFrom, Guid adminUserId, CancellationToken cancellationToken = default)
    {
        if (!DateOnly.TryParseExact(effectiveFrom?.Trim(), "yyyy-MM-dd", out var from))
            return Result<bool>.Failure("The date must look like 2026-12-01.");
        var worker = await _workers.GetAsync(workerId, cancellationToken);
        if (worker is null)
            return Result<bool>.Failure("Worker was not found.");
        if (await _workers.GetWageStartingAsync(workerId, from, cancellationToken) is not null)
            return Result<bool>.Failure("A wage already starts on that date. Pick a later date; history is never rewritten.");
        // A month whose salary has already been paid is settled. A wage dated inside it would recompute what that month was
        // worth after the owner paid against it, so the figure on his screen would change for a month he has closed (owner,
        // 7 Dec 2026: a wage change must not reach a settled month). The salary ledger is the record of what was paid.
        if (worker.LinkedUserId is { } account)
        {
            var settledMonth = new DateOnly(from.Year, from.Month, 1);
            var ledger = await _expenses.GetSalariesAsync(settledMonth, cancellationToken);
            if (ledger.Items.FirstOrDefault(row => row.StaffUserId == account) is { Paid: > 0m })
                return Result<bool>.Failure(
                    "This month's salary has already been paid, so its wage cannot change now. Pick the first day of a month that has not been settled.");
        }
        try
        {
            await _workers.AddWageAsync(WorkerWage.Set(workerId, monthlySalary, from, adminUserId), cancellationToken);
            _audit.Record(adminUserId, "Worker.WageSet", "Worker", workerId.ToString(), JsonSerializer.Serialize(new { monthlySalary, effectiveFrom = from.ToString("yyyy-MM-dd") }));
            await _unitOfWork.SaveChangesAsync(cancellationToken);
        }
        catch (BusinessRuleValidationException ex) { return Result<bool>.Failure(ex.Message); }
        catch (PersistenceConflictException) { return Result<bool>.Failure("A wage already starts on that date. Refresh and try again."); }
        return Result<bool>.Success(true);
    }

    public async Task<Result<bool>> SetDaysAsync(Guid workerId, string? month, decimal daysWorked, Guid adminUserId, CancellationToken cancellationToken = default)
    {
        if (!TryMonth(month, default, out var first) || month is null)
            return Result<bool>.Failure("The month must look like 2026-12.");
        if (await _workers.GetAsync(workerId, cancellationToken) is null)
            return Result<bool>.Failure("Worker was not found.");
        try
        {
            var row = await _workers.GetDaysAsync(workerId, first, cancellationToken);
            if (row is null) await _workers.AddDaysAsync(WorkerMonthDays.Create(workerId, first, daysWorked, adminUserId), cancellationToken);
            else row.Set(daysWorked, adminUserId);
            _audit.Record(adminUserId, "Worker.DaysSet", "Worker", workerId.ToString(), JsonSerializer.Serialize(new { month = first.ToString("yyyy-MM"), daysWorked }));
            await _unitOfWork.SaveChangesAsync(cancellationToken);
        }
        catch (BusinessRuleValidationException ex) { return Result<bool>.Failure(ex.Message); }
        catch (PersistenceConflictException) { return Result<bool>.Failure("The days changed meanwhile. Refresh and try again."); }
        return Result<bool>.Success(true);
    }

    private static bool TryMonth(string? text, DateOnly fallbackDay, out DateOnly first)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            first = new DateOnly(fallbackDay.Year, fallbackDay.Month, 1);
            return fallbackDay != default;
        }
        if (DateOnly.TryParseExact(text.Trim() + "-01", "yyyy-MM-dd", out var d)) { first = d; return true; }
        first = default;
        return false;
    }
}
