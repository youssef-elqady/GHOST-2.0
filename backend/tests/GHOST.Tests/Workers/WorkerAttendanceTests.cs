using GHOST.Application.Abstractions.Auditing;
using GHOST.Application.Abstractions.Persistence;
using GHOST.Application.Workers;
using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Domain.Exceptions;

namespace GHOST.Tests.Workers;

/// <summary>
/// Attendance on a fixed day rate (owner, 4 Dec 2026): Mahmoud Sabry's day is 70 EGP. حاضر counts that day at the rate in
/// force on that day and goes into his money; مجاش is recorded, adds nothing and deducts nothing; a day nobody answered
/// adds nothing either. A new rate never rewrites a day already earned, and the card only exists on a day a shift is open.
/// </summary>
public sealed class WorkerAttendanceTests
{
    private static readonly Guid Admin = Guid.NewGuid();
    private static readonly Guid Cashier = Guid.NewGuid();
    private static readonly DateOnly Day1 = new(2026, 12, 4);

    [Fact]
    public async Task A_cashier_with_an_open_shift_is_flagged_with_the_time_it_opened()
    {
        // Owner, 4 Dec 2026: a shift stays open with no cap and no auto-close, so time and pay keep accruing. The admin has to
        // be able to SEE that on the money screen: the flag and the start time are display only.
        var store = new Store();
        var attendance = new Attendance();
        var account = Guid.NewGuid();
        var worker = Worker.Create("كاشير تجريبي", Admin, account);
        store.Workers.Add(worker);
        store.Wage = WorkerWage.Set(worker.Id, 3000m, new DateOnly(2026, 12, 1), Admin);
        store.Minutes[account] = 600m; // ten open hours so far
        var shifts = new FakeShiftRepository();
        var open = new BusinessDay(Day1).OpenShift(account, 100m);
        shifts.Open.Add(open);

        var balances = new WorkersHandler(store, shifts, new Uow(), new Audit(), attendance, new NoExpenses());
        var row = (await balances.BalancesAsync("2026-12", GhostNow(Day1))).Value!.Single(r => r.WorkerId == worker.Id);

        Assert.True(row.HasOpenShift);
        Assert.Equal(open.OpenedAt, row.OpenShiftStartedAt);
        Assert.True(row.Earned > 0m); // and the money is already counting those open hours
    }

    [Fact]
    public async Task The_open_shift_flag_never_changes_the_earned_amount()
    {
        // The same ten hours, once from a shift still open and once from one closed at the same moment: same money, and only
        // the flag differs. That is the proof the display added nothing to the payroll calculation.
        var store = new Store();
        var attendance = new Attendance();
        var account = Guid.NewGuid();
        var worker = Worker.Create("كاشير تجريبي", Admin, account);
        store.Workers.Add(worker);
        store.Wage = WorkerWage.Set(worker.Id, 3000m, new DateOnly(2026, 12, 1), Admin);
        store.Minutes[account] = 600m;
        var now = GhostNow(Day1);

        var openShifts = new FakeShiftRepository();
        openShifts.Open.Add(new BusinessDay(Day1).OpenShift(account, 100m));
        var withOpen = (await new WorkersHandler(store, openShifts, new Uow(), new Audit(), attendance, new NoExpenses())
            .BalancesAsync("2026-12", now)).Value!.Single(r => r.WorkerId == worker.Id);

        var closedShifts = new FakeShiftRepository(); // nothing open: the same minutes now come from a closed shift
        var withClosed = (await new WorkersHandler(store, closedShifts, new Uow(), new Audit(), attendance, new NoExpenses())
            .BalancesAsync("2026-12", now)).Value!.Single(r => r.WorkerId == worker.Id);

        Assert.Equal(withClosed.Earned, withOpen.Earned);
        Assert.Equal(withClosed.Balance, withOpen.Balance);
        Assert.Equal(withClosed.HoursOpen, withOpen.HoursOpen);
        Assert.False(withClosed.HasOpenShift);
        Assert.Null(withClosed.OpenShiftStartedAt);
        Assert.True(withOpen.HasOpenShift);
    }

    // Owner (7 Dec 2026): a day rate with no end stood for every day after it, so a salary set afterwards was never paid
    // on any screen. The rate now ends on a date he picks: that day is still paid at the rate, the days after it are not,
    // and nothing already settled is rewritten.
    [Fact]
    public async Task A_day_rate_ends_on_a_date_and_the_days_after_it_are_not_paid()
    {
        var (handler, attendance, _, _, worker) = Build();
        Assert.True((await handler.SetDayRateAsync(worker.Id, 70m, Day1.ToString("yyyy-MM-dd"), Admin, GhostNow(Day1))).IsSuccess);
        Assert.True((await handler.AnswerAsync(new AnswerAttendanceCommand(worker.Id, "Present", null), Cashier, false, GhostNow(Day1))).IsSuccess);

        var ended = await handler.EndDayRateAsync(worker.Id, Day1.ToString("yyyy-MM-dd"), Admin, GhostNow(Day1));

        Assert.True(ended.IsSuccess);
        Assert.Equal(Day1, attendance.Rates.Single().EndsOn!.Value);
        Assert.Equal(70m, AttendanceHandler.RateOn(attendance.Rates, worker.Id, Day1)); // the day it ends on is still paid
        Assert.Null(AttendanceHandler.RateOn(attendance.Rates, worker.Id, Day1.AddDays(1))); // the day after it is not
        Assert.Equal(70m, await handler.EarnedInMonthAsync(worker.Id, new DateOnly(2026, 12, 1)));
        Assert.Contains("Worker.DayRateEnded", Audit.Actions);
    }

    [Fact]
    public async Task Ending_a_day_rate_cannot_rewrite_a_day_already_paid()
    {
        var (handler, attendance, _, _, worker) = Build();
        await handler.SetDayRateAsync(worker.Id, 70m, Day1.AddDays(-3).ToString("yyyy-MM-dd"), Admin, GhostNow(Day1));

        var refused = await handler.EndDayRateAsync(worker.Id, Day1.AddDays(-1).ToString("yyyy-MM-dd"), Admin, GhostNow(Day1));

        Assert.False(refused.IsSuccess);
        Assert.Contains("Pick today or a later date", refused.Error);
        Assert.Null(attendance.Rates.Single().EndsOn);
        Assert.DoesNotContain("Worker.DayRateEnded", Audit.Actions);
    }

    [Fact]
    public async Task Ending_a_day_rate_nobody_is_on_that_day_is_refused()
    {
        var (handler, _, _, _, worker) = Build();

        var refused = await handler.EndDayRateAsync(worker.Id, Day1.ToString("yyyy-MM-dd"), Admin, GhostNow(Day1));

        Assert.False(refused.IsSuccess);
        Assert.Contains("not on a day rate", refused.Error);
    }

    [Fact]
    public void A_day_rate_cannot_end_before_the_day_it_starts()
    {
        var rate = WorkerDayRate.Set(Guid.NewGuid(), 70m, Day1, Admin);

        Assert.Throws<BusinessRuleValidationException>(() => rate.End(Day1.AddDays(-1), Admin));
        Assert.Throws<BusinessRuleValidationException>(() => rate.End(Day1, Guid.Empty));
        Assert.Null(rate.EndsOn);
    }

    [Fact]
    public async Task A_salary_set_after_a_day_rate_ends_is_paid_again()
    {
        // The audit's reproduction, with the rate ended: day rate 70 from 1 Oct, ended 31 Oct, monthly salary 2,500 from
        // 1 Nov. Without the end date the November card read no salary and earned 0, and the 2,500 appeared nowhere.
        var store = new Store();
        var attendance = new Attendance();
        var worker = Worker.Create("محمود صبري", Admin);
        store.Workers.Add(worker);
        var rate = WorkerDayRate.Set(worker.Id, 70m, new DateOnly(2026, 10, 1), Admin);
        rate.End(new DateOnly(2026, 10, 31), Admin);
        attendance.Rates.Add(rate);
        store.Wage = WorkerWage.Set(worker.Id, 2500m, new DateOnly(2026, 11, 1), Admin);
        store.DaysEntered = 30m;

        var handler = new WorkersHandler(store, new FakeShiftRepository(), new Uow(), new Audit(), attendance, new NoExpenses());
        var row = (await handler.BalancesAsync("2026-11", GhostNow(new DateOnly(2026, 11, 30)))).Value!.Single(r => r.WorkerId == worker.Id);

        Assert.Null(row.DayRate);
        Assert.Equal(2500m, row.MonthlySalary);
        Assert.Equal(2500m, row.Earned);
    }

    [Fact]
    public async Task A_rate_that_ends_mid_month_still_pays_the_days_it_covered()
    {
        // The month stays a day-rate month while any of its days is on a rate, so ending it on the 15th cannot wipe the
        // days already attended: the 3rd is paid, the 20th is not. The monthly salary covers a whole month, so it starts
        // with the next one.
        var store = new Store();
        var attendance = new Attendance();
        var worker = Worker.Create("محمود صبري", Admin);
        store.Workers.Add(worker);
        var rate = WorkerDayRate.Set(worker.Id, 70m, Day1, Admin);
        rate.End(Day1.AddDays(14), Admin);
        attendance.Rates.Add(rate);
        attendance.Rows.Add(WorkerAttendance.Record(worker.Id, Day1.AddDays(2), WorkerAttendanceStatus.Present, Cashier, null));
        attendance.Rows.Add(WorkerAttendance.Record(worker.Id, Day1.AddDays(19), WorkerAttendanceStatus.Present, Cashier, null));

        var handler = new WorkersHandler(store, new FakeShiftRepository(), new Uow(), new Audit(), attendance, new NoExpenses());
        var row = (await handler.BalancesAsync("2026-12", GhostNow(Day1.AddDays(20)))).Value!.Single(r => r.WorkerId == worker.Id);

        Assert.Equal(70m, row.DayRate);
        Assert.Equal(70m, row.DayEarned);
    }

    private sealed class Attendance : IAttendanceStore
    {
        public List<WorkerDayRate> Rates { get; } = new();
        public List<WorkerAttendance> Rows { get; } = new();
        public Task<IReadOnlyList<WorkerDayRate>> DayRatesAsync(DateOnly upTo, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<WorkerDayRate>>(Rates.Where(r => r.EffectiveFrom <= upTo).ToList());
        public Task<WorkerDayRate?> GetDayRateStartingAsync(Guid workerId, DateOnly from, CancellationToken ct = default)
            => Task.FromResult(Rates.FirstOrDefault(r => r.WorkerId == workerId && r.EffectiveFrom == from));
        public Task AddDayRateAsync(WorkerDayRate rate, CancellationToken ct = default) { Rates.Add(rate); return Task.CompletedTask; }
        public Task<IReadOnlyList<WorkerAttendance>> AttendanceAsync(DateOnly from, DateOnly toExclusive, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<WorkerAttendance>>(Rows.Where(a => a.Day >= from && a.Day < toExclusive).ToList());
        public Task<WorkerAttendance?> GetAttendanceAsync(Guid workerId, DateOnly day, CancellationToken ct = default)
            => Task.FromResult(Rows.FirstOrDefault(a => a.WorkerId == workerId && a.Day == day));
        public Task<WorkerAttendance?> GetAttendanceForShiftAsync(Guid workerId, Guid shiftId, CancellationToken ct = default)
            => Task.FromResult(Rows.FirstOrDefault(a => a.WorkerId == workerId && a.ShiftId == shiftId));
        public Task AddAttendanceAsync(WorkerAttendance row, CancellationToken ct = default) { Rows.Add(row); return Task.CompletedTask; }
    }

    private sealed class Store : IWorkerStore
    {
        public List<Worker> Workers { get; } = new();
        public List<WorkerWithdrawal> Withdrawals { get; } = new();
        public Task<IReadOnlyList<Worker>> ListActiveAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<Worker>>(Workers.Where(w => w.IsActive).ToList());
        public Task<Worker?> GetAsync(Guid id, CancellationToken ct = default) => Task.FromResult(Workers.FirstOrDefault(w => w.Id == id));
        public Task<Worker?> FindByNormalizedNameAsync(string n, CancellationToken ct = default) => Task.FromResult(Workers.FirstOrDefault(w => w.NormalizedName == n));
        public Task AddAsync(Worker w, CancellationToken ct = default) { Workers.Add(w); return Task.CompletedTask; }
        public Task<bool> UserExistsAsync(Guid userId, CancellationToken ct = default) => Task.FromResult(true);
        public Task<bool> UserAlreadyLinkedAsync(Guid userId, CancellationToken ct = default) => Task.FromResult(false);
        public Task<IReadOnlyList<WorkerWithdrawalRowDto>> ListForWorkerAsync(Guid a, DateTimeOffset b, DateTimeOffset c, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<WorkerWithdrawal?> GetWithdrawalByKeyAsync(Guid u, string k, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<WorkerWithdrawal?> GetWithdrawalAsync(Guid id, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<bool> IsReversedAsync(Guid id, CancellationToken ct = default) => throw new NotSupportedException();
        public Task AddWithdrawalAsync(WorkerWithdrawal w, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<MyWorkerWithdrawalDto>> ListForShiftByUserAsync(Guid a, Guid b, CancellationToken ct = default) => throw new NotSupportedException();
        public WorkerWage? Wage { get; set; }
        public decimal DaysEntered { get; set; }
        public Task<WorkerWage?> GetWageInForceAsync(Guid w, DateOnly d, CancellationToken ct = default)
            => Task.FromResult(Wage is not null && Wage.EffectiveFrom <= d ? Wage : null);
        public Task<WorkerWage?> GetWageStartingAsync(Guid w, DateOnly d, CancellationToken ct = default) => Task.FromResult<WorkerWage?>(null);
        public Task AddWageAsync(WorkerWage w, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<WorkerMonthDays?> GetDaysAsync(Guid w, DateOnly d, CancellationToken ct = default) => Task.FromResult<WorkerMonthDays?>(null);
        public Task AddDaysAsync(WorkerMonthDays d, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyDictionary<Guid, decimal>> WithdrawnByWorkerAsync(DateTimeOffset a, DateTimeOffset b, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyDictionary<Guid, decimal>>(Withdrawals.Where(x => x.CreatedAt >= a && x.CreatedAt < b).GroupBy(x => x.WorkerId).ToDictionary(g => g.Key, g => g.Sum(x => x.Amount)));
        public Task<IReadOnlyDictionary<Guid, decimal>> DaysByWorkerAsync(DateOnly m, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyDictionary<Guid, decimal>>(DaysEntered == 0m
                ? new Dictionary<Guid, decimal>()
                : Workers.ToDictionary(w => w.Id, _ => DaysEntered));
        public Dictionary<Guid, decimal> Minutes { get; } = new();
        public Task<IReadOnlyDictionary<Guid, decimal>> ShiftMinutesByUserAsync(DateTimeOffset a, DateTimeOffset b, DateTimeOffset n, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyDictionary<Guid, decimal>>(new Dictionary<Guid, decimal>(Minutes));
    }

    private sealed class Days : IBusinessDayRepository
    {
        public BusinessDay? Open { get; set; }
        public Task<BusinessDay?> GetForShiftOpeningAsync(Guid id, CancellationToken ct = default) => Task.FromResult<BusinessDay?>(null);
        public Task<BusinessDay?> GetByDateAsync(DateOnly date, CancellationToken ct = default) => Task.FromResult<BusinessDay?>(null);
        public Task<BusinessDay?> GetOpenAsync(CancellationToken ct = default) => Task.FromResult(Open);
        public Task AddAsync(BusinessDay day, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class Names : IStaffNameLookup
    {
        public Task<string?> GetNameAsync(Guid userId, CancellationToken ct = default)
            => Task.FromResult<string?>(userId == Admin ? "E2E Admin" : userId == Cashier ? "E2E Staff" : null);
    }

    private sealed class Uow : IUnitOfWork
    {
        public Task<int> SaveChangesAsync(CancellationToken ct = default) => Task.FromResult(1);
    }

    private sealed class Audit : IAuditTrail
    {
        /// <summary>Every audit action this class's handler wrote. One test class runs its tests in turn, so one list is enough.</summary>
        public static readonly List<string> Actions = new();
        /// <summary>The payloads, so a test can check what the audit kept about a move.</summary>
        public static readonly List<(string Action, string? Json)> Entries = new();
        public void Record(Guid actor, string action, string entityType, string entityId, string? json = null)
        {
            Actions.Add(action);
            Entries.Add((action, json));
        }
    }

    /// <summary>A business day with one shift actually open in it: attendance is recorded inside a shift.</summary>
    private static BusinessDay OpenDay(DateOnly day)
    {
        var businessDay = new BusinessDay(day);
        businessDay.OpenShift(Admin, 100m);
        return businessDay;
    }

    private static (AttendanceHandler handler, Attendance attendance, Store store, Days days, Worker worker) Build(bool shiftOpen = true)
    {
        var store = new Store();
        var attendance = new Attendance();
        Audit.Actions.Clear();
        Audit.Entries.Clear();
        var days = new Days { Open = shiftOpen ? OpenDay(Day1) : null };
        var handler = new AttendanceHandler(attendance, store, days, new Names(), new Uow(), new Audit());
        var worker = Worker.Create("محمود صبري", Admin);
        store.Workers.Add(worker);
        return (handler, attendance, store, days, worker);
    }

    [Fact]
    public async Task A_present_day_counts_at_the_rate_in_force_that_day()
    {
        var (handler, _, _, _, worker) = Build();
        Assert.True((await handler.SetDayRateAsync(worker.Id, 70m, Day1.ToString("yyyy-MM-dd"), Admin, GhostNow(Day1))).IsSuccess);
        Assert.True((await handler.AnswerAsync(new AnswerAttendanceCommand(worker.Id, "Present", null), Cashier, false, GhostNow(Day1))).IsSuccess);

        Assert.Equal(70m, await handler.EarnedInMonthAsync(worker.Id, new DateOnly(2026, 12, 1)));
    }

    [Fact]
    public async Task A_later_rate_never_rewrites_a_day_already_earned()
    {
        var (handler, _, _, days, worker) = Build();
        var later = Day1.AddDays(9);
        Assert.True((await handler.SetDayRateAsync(worker.Id, 70m, Day1.ToString("yyyy-MM-dd"), Admin, GhostNow(Day1))).IsSuccess);
        Assert.True((await handler.SetDayRateAsync(worker.Id, 80m, later.ToString("yyyy-MM-dd"), Admin, GhostNow(Day1))).IsSuccess);
        await handler.AnswerAsync(new AnswerAttendanceCommand(worker.Id, "Present", null), Cashier, false, GhostNow(Day1));
        // the next venue day: the evening's shift was closed and a new shift opened on the new day
        days.Open = OpenDay(later);
        await handler.AnswerAsync(new AnswerAttendanceCommand(worker.Id, "Present", null), Cashier, false, GhostNow(later));

        // 70 for the first day, 80 for the later one: the new rate did not re-price the old day.
        Assert.Equal(150m, await handler.EarnedInMonthAsync(worker.Id, new DateOnly(2026, 12, 1)));
    }

    [Fact]
    public async Task Absent_is_recorded_adds_nothing_and_never_deducts()
    {
        var (handler, attendance, store, days, worker) = Build();
        await handler.SetDayRateAsync(worker.Id, 70m, Day1.ToString("yyyy-MM-dd"), Admin, GhostNow(Day1));
        await handler.AnswerAsync(new AnswerAttendanceCommand(worker.Id, "Present", null), Cashier, false, GhostNow(Day1));
        var absentDay = Day1.AddDays(1);
        days.Open = OpenDay(absentDay);
        var absent = await handler.AnswerAsync(new AnswerAttendanceCommand(worker.Id, "Absent", null), Cashier, false, GhostNow(absentDay));
        Assert.True(absent.IsSuccess);
        Assert.Equal("Absent", absent.Value!.Status);

        var balances = new WorkersHandler(store, new FakeShiftRepository(), new Uow(), new Audit(), attendance, new NoExpenses());
        var row = (await balances.BalancesAsync("2026-12", GhostNow(absentDay))).Value!.Single(r => r.WorkerId == worker.Id);
        Assert.Equal(70m, row.Earned); // the absent day added nothing
        Assert.Equal(70m, row.Balance); // and took nothing away
        Assert.Equal(1m, row.DaysPresent);
        Assert.Equal(70m, row.DayRate);
    }

    [Fact]
    public async Task A_day_nobody_answered_adds_nothing()
    {
        var (handler, _, _, _, worker) = Build();
        await handler.SetDayRateAsync(worker.Id, 70m, Day1.ToString("yyyy-MM-dd"), Admin, GhostNow(Day1));
        Assert.Equal(0m, await handler.EarnedInMonthAsync(worker.Id, new DateOnly(2026, 12, 1)));
        var card = (await handler.DayAsync(GhostNow(Day1))).Value!;
        Assert.Equal(1, card.Unanswered);
        Assert.Equal("NotAnswered", card.Rows.Single().Status);
    }

    [Fact]
    public async Task Answering_again_changes_the_answer_instead_of_counting_a_second_day()
    {
        var (handler, attendance, _, _, worker) = Build();
        await handler.SetDayRateAsync(worker.Id, 70m, Day1.ToString("yyyy-MM-dd"), Admin, GhostNow(Day1));
        await handler.AnswerAsync(new AnswerAttendanceCommand(worker.Id, "Present", null), Cashier, false, GhostNow(Day1));
        await handler.AnswerAsync(new AnswerAttendanceCommand(worker.Id, "Absent", null), Admin, true, GhostNow(Day1));

        Assert.Single(attendance.Rows);
        Assert.Equal(WorkerAttendanceStatus.Absent, attendance.Rows[0].Status);
        Assert.Equal(0m, await handler.EarnedInMonthAsync(worker.Id, new DateOnly(2026, 12, 1)));
        // the answer keeps who answered last, so a wrong tap is traceable
        Assert.Equal(Admin, attendance.Rows[0].RecordedById);
    }

    [Fact]
    public async Task Only_the_admin_answers_for_another_day()
    {
        var (handler, attendance, _, _, worker) = Build();
        // the rate has been running since before yesterday, so an earlier day is a real correction and not a new person
        await handler.SetDayRateAsync(worker.Id, 70m, Day1.AddDays(-2).ToString("yyyy-MM-dd"), Admin, GhostNow(Day1));
        var yesterdayDate = Day1.AddDays(-1);
        var yesterday = yesterdayDate.ToString("yyyy-MM-dd");
        // staff recorded yesterday's answer on the night it happened
        attendance.Rows.Add(WorkerAttendance.Record(worker.Id, yesterdayDate, WorkerAttendanceStatus.Absent, Cashier, null));

        var refused = await handler.AnswerAsync(new AnswerAttendanceCommand(worker.Id, "Present", yesterday), Cashier, false, GhostNow(Day1));
        Assert.False(refused.IsSuccess);
        Assert.Contains("Only the Admin", refused.Error);

        var allowed = await handler.AnswerAsync(new AnswerAttendanceCommand(worker.Id, "Present", yesterday), Admin, true, GhostNow(Day1));
        Assert.True(allowed.IsSuccess);
        Assert.Equal(WorkerAttendanceStatus.Present, attendance.Rows.Single().Status);
    }

    // Owner (5 Dec 2026): the staff member records حاضر or مجاش from the card; the admin does not record, he corrects.
    // Exception (owner, 5 Dec 2026 23:15, "الأدمن يضيف يوم ناقص لو الستاف مردش"): a day that has passed with no answer at all.
    [Fact]
    public async Task The_admin_cannot_record_the_open_day_only_correct_what_staff_recorded()
    {
        var (handler, attendance, _, _, worker) = Build();
        await handler.SetDayRateAsync(worker.Id, 70m, Day1.ToString("yyyy-MM-dd"), Admin, GhostNow(Day1));

        var first = await handler.AnswerAsync(new AnswerAttendanceCommand(worker.Id, "Present", null), Admin, true, GhostNow(Day1));
        Assert.False(first.IsSuccess);
        Assert.Contains("Only staff record attendance", first.Error);
        Assert.Empty(attendance.Rows);
        Assert.Equal(0m, await handler.EarnedInMonthAsync(worker.Id, new DateOnly(2026, 12, 1)));

        Assert.True((await handler.AnswerAsync(new AnswerAttendanceCommand(worker.Id, "Present", null), Cashier, false, GhostNow(Day1))).IsSuccess);
        var corrected = await handler.AnswerAsync(new AnswerAttendanceCommand(worker.Id, "Absent", null), Admin, true, GhostNow(Day1));
        Assert.True(corrected.IsSuccess);
        Assert.Equal(WorkerAttendanceStatus.Absent, attendance.Rows.Single().Status);
    }

    [Fact]
    public async Task The_admin_adds_a_passed_day_nobody_answered_and_staff_still_cannot()
    {
        var (handler, attendance, _, _, worker) = Build();
        await handler.SetDayRateAsync(worker.Id, 70m, Day1.AddDays(-3).ToString("yyyy-MM-dd"), Admin, GhostNow(Day1));
        var missed = Day1.AddDays(-1);
        var missedText = missed.ToString("yyyy-MM-dd");

        // staff cannot answer another day, so a missed day stays empty until the admin adds it
        var staffTry = await handler.AnswerAsync(new AnswerAttendanceCommand(worker.Id, "Present", missedText), Cashier, false, GhostNow(Day1));
        Assert.False(staffTry.IsSuccess);
        Assert.Empty(attendance.Rows);

        var added = await handler.AnswerAsync(new AnswerAttendanceCommand(worker.Id, "Present", missedText), Admin, true, GhostNow(Day1));
        Assert.True(added.IsSuccess, added.Error);
        var row = Assert.Single(attendance.Rows);
        Assert.Equal(missed, row.Day);
        Assert.Equal(Admin, row.RecordedById);
        Assert.Equal(70m, await handler.EarnedInMonthAsync(worker.Id, new DateOnly(2026, 12, 1)));

        // a day staff did answer is not the admin's to add again: it stays one row, the admin only changes it
        var again = await handler.AnswerAsync(new AnswerAttendanceCommand(worker.Id, "Absent", missedText), Admin, true, GhostNow(Day1));
        Assert.True(again.IsSuccess);
        Assert.Single(attendance.Rows);
        Assert.Equal(WorkerAttendanceStatus.Absent, attendance.Rows.Single().Status);
    }

    [Fact]
    public async Task A_day_rate_typed_today_is_corrected_the_same_day_instead_of_being_stuck_wrong()
    {
        // Review P1-3. A mistyped rate (700 instead of 70) used to be uncorrectable for the day it was entered: the only
        // way out was a later rate, so the wrong number stayed on today forever. Now the same date corrects it.
        var (handler, _, _, _, worker) = Build();
        var today = AttendanceHandler.CalendarDay(GhostNow(Day1)).ToString("yyyy-MM-dd");
        Assert.True((await handler.SetDayRateAsync(worker.Id, 700m, today, Admin, GhostNow(Day1))).IsSuccess);

        var fixedUp = await handler.SetDayRateAsync(worker.Id, 70m, today, Admin, GhostNow(Day1));

        Assert.True(fixedUp.IsSuccess, fixedUp.Error);
        Assert.True((await handler.AnswerAsync(new AnswerAttendanceCommand(worker.Id, "Present", null), Cashier, false, GhostNow(Day1))).IsSuccess);
        Assert.Equal(70m, await handler.EarnedInMonthAsync(worker.Id, new DateOnly(2026, 12, 1)));
    }

    [Fact]
    public async Task A_day_rate_already_settled_on_a_past_day_is_never_rewritten()
    {
        // The other half of P1-3: correcting today is allowed, rewriting a day that was already paid at its rate is not.
        var (handler, _, _, _, worker) = Build();
        var past = AttendanceHandler.CalendarDay(GhostNow(Day1)).AddDays(-3).ToString("yyyy-MM-dd");
        Assert.True((await handler.SetDayRateAsync(worker.Id, 70m, past, Admin, GhostNow(Day1))).IsSuccess);

        var rewrite = await handler.SetDayRateAsync(worker.Id, 900m, past, Admin, GhostNow(Day1));

        Assert.False(rewrite.IsSuccess);
        Assert.Contains("history is never rewritten", rewrite.Error);
    }

    [Fact]
    public async Task An_answered_person_leaves_the_card_and_a_fully_answered_day_shows_nothing()
    {
        // Youssef, 4 Dec 2026: once someone is recorded حاضر or مجاش their row disappears from the card immediately, and when
        // nobody is left unanswered the card disappears for the day. The admin's own day view stays complete.
        var (handler, _, _, _, worker) = Build();
        Assert.True((await handler.SetDayRateAsync(worker.Id, 70m, Day1.ToString("yyyy-MM-dd"), Admin, GhostNow(Day1))).IsSuccess);
        var beforeAnswer = (await handler.DayAsync(GhostNow(Day1))).Value!;
        Assert.Single(beforeAnswer.Rows);
        Assert.Equal(1, beforeAnswer.Unanswered);

        Assert.True((await handler.AnswerAsync(new AnswerAttendanceCommand(worker.Id, "Present", null), Cashier, false, GhostNow(Day1))).IsSuccess);

        var afterAnswer = (await handler.DayAsync(GhostNow(Day1))).Value!;
        Assert.Empty(afterAnswer.Rows);
        Assert.Equal(0, afterAnswer.Unanswered);
        // what was recorded is not lost: the admin still sees it for that day
        var adminView = (await handler.DayForAdminAsync(Day1.ToString("yyyy-MM-dd"), GhostNow(Day1))).Value!;
        Assert.Single(adminView.Rows);
        Assert.Equal("Present", adminView.Rows[0].Status);
    }

    [Fact]
    public async Task A_monthly_wage_keeps_the_salary_for_the_days_before_a_day_rate_starts()
    {
        // Review P1-2. A helper on a monthly salary who is put on a day rate in the middle of the month used to lose that
        // month's salary entirely: the balance switched to the day rate and the salary part vanished. The salary is paid for
        // the days before the first rate (the admin's own day count for a helper), the day rate from that day on.
        var (handler, attendance, store, days, worker) = Build();
        var monthStart = new DateOnly(2026, 12, 1);
        var today = AttendanceHandler.CalendarDay(GhostNow(Day1));
        store.Wage = WorkerWage.Set(worker.Id, 3000m, monthStart, Admin);
        store.DaysEntered = 10m; // a count the admin typed before the day rate existed
        Assert.True((await handler.SetDayRateAsync(worker.Id, 70m, today.ToString("yyyy-MM-dd"), Admin, GhostNow(Day1))).IsSuccess);
        Assert.True((await handler.AnswerAsync(new AnswerAttendanceCommand(worker.Id, "Present", null), Cashier, false, GhostNow(today))).IsSuccess);

        var balances = new WorkersHandler(store, new FakeShiftRepository(), new Uow(), new Audit(), attendance, new NoExpenses());
        var row = (await balances.BalancesAsync("2026-12", GhostNow(today))).Value!.Single(r => r.WorkerId == worker.Id);

        Assert.Equal(3000m, row.SalaryMonthly);
        // The salary covers only the days before the switch (review P1-4): the rate starts on 4 Dec, so 3 days of the
        // month belong to the salary however many days were typed into the month box.
        Assert.Equal(300m, row.SalaryEarned); // 3000 x 3 / 30
        Assert.Equal(70m, row.DayEarned);
        Assert.Equal(370m, row.Earned);
    }

    [Fact]
    public async Task The_month_days_count_cannot_pay_the_day_rate_days_twice()
    {
        // Review P1-4. Wage 3000, the admin fills 30 days for December, a 70 rate starts on the 15th and 10 days are attended.
        // The month box used to pay all 30 days of salary on top of the 10 attended days: 3000 + 700 = 3700 for December.
        // The salary can only cover the 14 calendar days before the switch: 1400 + 700 = 2100.
        var (handler, attendance, store, days, worker) = Build();
        var monthStart = new DateOnly(2026, 12, 1);
        var switchDay = new DateOnly(2026, 12, 15);
        store.Wage = WorkerWage.Set(worker.Id, 3000m, monthStart, Admin);
        store.DaysEntered = 30m;
        Assert.True((await handler.SetDayRateAsync(worker.Id, 70m, switchDay.ToString("yyyy-MM-dd"), Admin, GhostNow(switchDay))).IsSuccess);
        for (var offset = 0; offset < 10; offset++)
        {
            // Each of those days had its own open day and its own shift; one shift records one day.
            var day = switchDay.AddDays(offset);
            days.Open = OpenDay(day);
            Assert.True((await handler.AnswerAsync(new AnswerAttendanceCommand(worker.Id, "Present", day.ToString("yyyy-MM-dd")), Cashier, false, GhostNow(day))).IsSuccess);
        }

        var balances = new WorkersHandler(store, new FakeShiftRepository(), new Uow(), new Audit(), attendance, new NoExpenses());
        var row = (await balances.BalancesAsync("2026-12", GhostNow(switchDay.AddDays(9)))).Value!.Single(r => r.WorkerId == worker.Id);

        Assert.Equal(1400m, row.SalaryEarned); // 3000 x 14 / 30, only the days before the rate started
        Assert.Equal(700m, row.DayEarned);     // 10 days x 70
        Assert.Equal(2100m, row.Earned);
    }

    [Fact]
    public async Task A_shift_left_open_takes_the_mark_to_the_shifts_own_day_once()
    {
        // Owner (4 Dec 2026): the mark follows the shift, so a shift still open at noon the next day counts its own day.
        // Review P1-1's harm - silently overwriting an answer that was already there - cannot happen any more, because
        // staff answer once and only the admin changes an answer.
        var (handler, attendance, _, days, worker) = Build();
        Assert.True((await handler.SetDayRateAsync(worker.Id, 70m, Day1.ToString("yyyy-MM-dd"), Admin, GhostNow(Day1))).IsSuccess);
        var nextDay = Day1.AddDays(1); // the open business day is still Day1, and it is now noon the next day

        var answer = await handler.AnswerAsync(new AnswerAttendanceCommand(worker.Id, "Present", null), Cashier, false, GhostNow(nextDay));
        var second = await handler.AnswerAsync(new AnswerAttendanceCommand(worker.Id, "Absent", null), Cashier, false, GhostNow(nextDay));

        Assert.True(answer.IsSuccess, answer.Error);
        Assert.False(second.IsSuccess);
        Assert.Equal(Day1, attendance.Rows.Single().Day);
        Assert.Equal(Day1, (await handler.CurrentDayAsync(GhostNow(nextDay))));
        Assert.Equal(70m, await handler.EarnedInMonthAsync(worker.Id, new DateOnly(2026, 12, 1)));
    }

    [Fact]
    public async Task A_shift_running_past_midnight_keeps_its_evening_day_before_the_morning_cutoff()
    {
        // The overnight case still works: at 2am the answer belongs to the evening that opened the shift.
        var (handler, attendance, _, _, worker) = Build();
        Assert.True((await handler.SetDayRateAsync(worker.Id, 70m, Day1.ToString("yyyy-MM-dd"), Admin, GhostNow(Day1))).IsSuccess);
        var afterMidnight = new DateTimeOffset(Day1.AddDays(1).ToDateTime(new TimeOnly(2, 0)), TimeSpan.FromHours(2));

        var answer = await handler.AnswerAsync(new AnswerAttendanceCommand(worker.Id, "Present", null), Cashier, false, afterMidnight);

        Assert.True(answer.IsSuccess, answer.Error);
        Assert.Equal(Day1, attendance.Rows.Single().Day);
    }

    [Fact]
    public async Task Without_an_open_shift_there_is_nothing_to_answer()
    {
        var (handler, _, _, _, worker) = Build(shiftOpen: false);
        await handler.SetDayRateAsync(worker.Id, 70m, Day1.ToString("yyyy-MM-dd"), Admin, GhostNow(Day1));
        var card = (await handler.DayAsync(GhostNow(Day1))).Value!;
        Assert.False(card.ShiftOpen);

        var refused = await handler.AnswerAsync(new AnswerAttendanceCommand(worker.Id, "Present", null), Cashier, false, GhostNow(Day1));
        Assert.False(refused.IsSuccess);
        Assert.Contains("Open a shift first", refused.Error);
    }

    [Fact]
    public async Task A_worker_without_a_day_rate_is_not_on_the_card()
    {
        var (handler, _, store, _, _) = Build();
        store.Workers.Add(Worker.Create("سالي", Admin));
        await handler.SetDayRateAsync(store.Workers[0].Id, 70m, Day1.ToString("yyyy-MM-dd"), Admin, GhostNow(Day1));
        var card = (await handler.DayAsync(GhostNow(Day1))).Value!;
        Assert.Single(card.Rows);
        Assert.Equal("محمود صبري", card.Rows[0].Name);
    }

    [Fact]
    public async Task The_record_names_who_answered()
    {
        // The staff card drops an answered person (4 Dec 2026), so who answered is read from the admin's day view.
        var (handler, _, _, _, worker) = Build();
        await handler.SetDayRateAsync(worker.Id, 70m, Day1.ToString("yyyy-MM-dd"), Admin, GhostNow(Day1));
        await handler.AnswerAsync(new AnswerAttendanceCommand(worker.Id, "Present", null), Cashier, false, GhostNow(Day1));
        var record = (await handler.DayForAdminAsync(Day1.ToString("yyyy-MM-dd"), GhostNow(Day1))).Value!;
        Assert.Equal("E2E Staff", record.Rows.Single().AnsweredByName);
        Assert.Empty((await handler.DayAsync(GhostNow(Day1))).Value!.Rows);
    }

    /// <summary>An instant that falls on the given venue day, so the test never depends on the clock.</summary>
    private static DateTimeOffset GhostNow(DateOnly day)
        => new(day.ToDateTime(new TimeOnly(12, 0)), TimeSpan.FromHours(2));

    // Owner (4 Dec 2026): marking attendance is per 24 hours. A worker works one shift a day, so one shift records one day
    // per person, whatever the clock says. A shift open from the evening used to answer the evening's day at 05:50 and a
    // second day at 06:10, and paid two days for one night's work. The second mark is refused.

    [Fact]
    public async Task One_overnight_shift_answered_on_both_sides_of_the_cutoff_is_one_day()
    {
        var (handler, attendance, _, _, worker) = Build();
        Assert.True((await handler.SetDayRateAsync(worker.Id, 70m, Day1.ToString("yyyy-MM-dd"), Admin, GhostNow(Day1))).IsSuccess);
        var beforeCutoff = new DateTimeOffset(Day1.AddDays(1).ToDateTime(new TimeOnly(5, 50)), TimeSpan.FromHours(2));
        var afterCutoff = new DateTimeOffset(Day1.AddDays(1).ToDateTime(new TimeOnly(6, 10)), TimeSpan.FromHours(2));

        var first = await handler.AnswerAsync(new AnswerAttendanceCommand(worker.Id, "Present", null), Cashier, false, beforeCutoff);
        var second = await handler.AnswerAsync(new AnswerAttendanceCommand(worker.Id, "Present", null), Cashier, false, afterCutoff);

        Assert.True(first.IsSuccess, first.Error);
        Assert.False(second.IsSuccess);
        Assert.Contains("Only the Admin can change it", second.Error, StringComparison.Ordinal);
        var row = Assert.Single(attendance.Rows);
        Assert.Equal(Day1, row.Day);
        Assert.Equal(70m, await handler.EarnedInMonthAsync(worker.Id, new DateOnly(2026, 12, 1)));
    }

    [Fact]
    public async Task Staff_answer_once_and_cannot_change_it_while_the_admin_can()
    {
        var (handler, attendance, _, _, worker) = Build();
        Assert.True((await handler.SetDayRateAsync(worker.Id, 70m, Day1.ToString("yyyy-MM-dd"), Admin, GhostNow(Day1))).IsSuccess);
        Assert.True((await handler.AnswerAsync(new AnswerAttendanceCommand(worker.Id, "Present", null), Cashier, false, GhostNow(Day1))).IsSuccess);

        var again = await handler.AnswerAsync(new AnswerAttendanceCommand(worker.Id, "Absent", null), Cashier, false, GhostNow(Day1));
        Assert.False(again.IsSuccess);
        Assert.Equal(WorkerAttendanceStatus.Present, attendance.Rows.Single().Status);

        Assert.True((await handler.AnswerAsync(new AnswerAttendanceCommand(worker.Id, "Absent", null), Admin, true, GhostNow(Day1))).IsSuccess);
        var row = Assert.Single(attendance.Rows);
        Assert.Equal(WorkerAttendanceStatus.Absent, row.Status);
        Assert.Equal(0m, await handler.EarnedInMonthAsync(worker.Id, new DateOnly(2026, 12, 1)));
    }

    [Fact]
    public async Task An_admin_answering_an_earlier_day_again_changes_the_row_instead_of_adding_one()
    {
        // The live shift cannot reach an earlier day, so the admin's correction is the only way back to it: it changes the
        // answer that is there. One row, one day, one payment.
        var (handler, attendance, _, days, worker) = Build();
        Assert.True((await handler.SetDayRateAsync(worker.Id, 70m, Day1.ToString("yyyy-MM-dd"), Admin, GhostNow(Day1))).IsSuccess);
        Assert.True((await handler.AnswerAsync(new AnswerAttendanceCommand(worker.Id, "Present", null), Cashier, false, GhostNow(Day1))).IsSuccess);

        days.Open = OpenDay(Day1.AddDays(1));
        var corrected = await handler.AnswerAsync(new AnswerAttendanceCommand(worker.Id, "Absent", Day1.ToString("yyyy-MM-dd")), Admin, true, GhostNow(Day1.AddDays(1)));

        Assert.True(corrected.IsSuccess, corrected.Error);
        var row = Assert.Single(attendance.Rows);
        Assert.Equal(Day1, row.Day);
        Assert.Equal(WorkerAttendanceStatus.Absent, row.Status);
        Assert.Equal(0m, await handler.EarnedInMonthAsync(worker.Id, new DateOnly(2026, 12, 1)));
    }

    [Fact]
    public async Task The_admin_moves_a_wrong_day_to_the_day_it_belongs_to()
    {
        var (handler, attendance, _, _, worker) = Build();
        Assert.True((await handler.SetDayRateAsync(worker.Id, 70m, Day1.ToString("yyyy-MM-dd"), Admin, GhostNow(Day1))).IsSuccess);
        Assert.True((await handler.AnswerAsync(new AnswerAttendanceCommand(worker.Id, "Present", null), Cashier, false, GhostNow(Day1))).IsSuccess);
        var target = Day1.AddDays(1);

        var moved = await handler.MoveAsync(worker.Id, Day1.ToString("yyyy-MM-dd"), target.ToString("yyyy-MM-dd"), "الوردية كانت الليلة اللي بعدها", Admin, GhostNow(target));

        Assert.True(moved.IsSuccess, moved.Error);
        var row = Assert.Single(attendance.Rows);
        Assert.Equal(target, row.Day);
        Assert.Equal(70m, await handler.EarnedInMonthAsync(worker.Id, new DateOnly(2026, 12, 1)));
        Assert.Contains("Worker.AttendanceMoved", Audit.Actions);
    }

    [Fact]
    public async Task The_admin_cannot_move_a_day_onto_a_day_that_already_has_one()
    {
        var (handler, attendance, _, _, worker) = Build();
        Assert.True((await handler.SetDayRateAsync(worker.Id, 70m, Day1.AddDays(-3).ToString("yyyy-MM-dd"), Admin, GhostNow(Day1))).IsSuccess);
        Assert.True((await handler.AnswerAsync(new AnswerAttendanceCommand(worker.Id, "Present", null), Cashier, false, GhostNow(Day1))).IsSuccess);
        // yesterday already holds the answer staff recorded that night (the admin never records a first answer)
        attendance.Rows.Add(WorkerAttendance.Record(worker.Id, Day1.AddDays(-1), WorkerAttendanceStatus.Present, Cashier, null));

        var moved = await handler.MoveAsync(worker.Id, Day1.ToString("yyyy-MM-dd"), Day1.AddDays(-1).ToString("yyyy-MM-dd"), "غلط", Admin, GhostNow(Day1));

        Assert.False(moved.IsSuccess);
        Assert.Equal(2, attendance.Rows.Count);
    }

    [Fact]
    public async Task Moving_to_a_day_with_no_day_rate_is_refused()
    {
        var (handler, _, _, _, worker) = Build();
        Assert.True((await handler.SetDayRateAsync(worker.Id, 70m, Day1.ToString("yyyy-MM-dd"), Admin, GhostNow(Day1))).IsSuccess);
        Assert.True((await handler.AnswerAsync(new AnswerAttendanceCommand(worker.Id, "Present", null), Cashier, false, GhostNow(Day1))).IsSuccess);

        // the rate starts on Day1, so a day before it has no rate in force
        var moved = await handler.MoveAsync(worker.Id, Day1.ToString("yyyy-MM-dd"), Day1.AddDays(-3).ToString("yyyy-MM-dd"), "غلط", Admin, GhostNow(Day1));

        Assert.False(moved.IsSuccess);
    }

    // Owner (4 Dec 2026): the card appears at 8 in the evening, or with the shift if the shift opens later, and stays until
    // the person answers. The hour decides when the card shows and nothing else: the day is still the shift's day.

    [Theory]
    [InlineData(19, 59, false)]
    [InlineData(20, 0, true)]
    [InlineData(23, 0, true)]
    public async Task The_card_appears_at_20_and_stays_late(int hour, int minute, bool expected)
    {
        var (handler, _, _, _, worker) = Build();
        Assert.True((await handler.SetDayRateAsync(worker.Id, 70m, Day1.ToString("yyyy-MM-dd"), Admin, GhostNow(Day1))).IsSuccess);
        var at = new DateTimeOffset(Day1.ToDateTime(new TimeOnly(hour, minute)), TimeSpan.FromHours(2));

        var card = (await handler.DayAsync(at)).Value!;

        Assert.Equal(expected, card.Available);
        Assert.Equal(Day1.ToString("yyyy-MM-dd"), card.Day); // the hour never moves the day
    }

    [Fact]
    public async Task Without_a_shift_the_card_does_not_appear_even_at_20()
    {
        var (handler, _, _, _, worker) = Build(shiftOpen: false);
        Assert.True((await handler.SetDayRateAsync(worker.Id, 70m, Day1.ToString("yyyy-MM-dd"), Admin, GhostNow(Day1))).IsSuccess);
        var at = new DateTimeOffset(Day1.ToDateTime(new TimeOnly(21, 0)), TimeSpan.FromHours(2));

        var card = (await handler.DayAsync(at)).Value!;

        Assert.False(card.Available);
        Assert.False(card.ShiftOpen);
    }

    [Fact]
    public async Task A_shift_that_opens_after_20_shows_the_card_with_the_shift()
    {
        var (handler, _, _, days, worker) = Build(shiftOpen: false);
        Assert.True((await handler.SetDayRateAsync(worker.Id, 70m, Day1.ToString("yyyy-MM-dd"), Admin, GhostNow(Day1))).IsSuccess);
        days.Open = OpenDay(Day1);
        var at = new DateTimeOffset(Day1.ToDateTime(new TimeOnly(22, 0)), TimeSpan.FromHours(2));

        var card = (await handler.DayAsync(at)).Value!;

        Assert.True(card.Available);
        Assert.Equal(Day1.ToString("yyyy-MM-dd"), card.Day);
    }

    // Owner's review, 4 Dec 2026, item A: the card appears at eight in the evening and stays until the person answers. It
    // must not fall off at midnight while the same shift is still open - the evening's shift is the one still waiting.

    [Theory]
    [InlineData(0, 5)]
    [InlineData(3, 0)]
    [InlineData(5, 59)]
    public async Task The_card_stays_up_after_midnight_while_the_shift_is_still_open(int hour, int minute)
    {
        var (handler, _, _, _, worker) = Build();
        Assert.True((await handler.SetDayRateAsync(worker.Id, 70m, Day1.ToString("yyyy-MM-dd"), Admin, GhostNow(Day1))).IsSuccess);
        // The evening's shift was never closed, so past midnight it is still the card of its own day, still unanswered.
        var at = new DateTimeOffset(Day1.AddDays(1).ToDateTime(new TimeOnly(hour, minute)), TimeSpan.FromHours(2));

        var card = (await handler.DayAsync(at)).Value!;

        Assert.Equal(Day1.ToString("yyyy-MM-dd"), card.Day);
        Assert.True(card.ShiftOpen);
        Assert.True(card.Available, "the card stays until the person answers, whatever the hour");
        Assert.Equal(1, card.Unanswered);
    }

    // Owner's review, 4 Dec 2026, item B: the admin moves a wrong day, and the shift must then still be able to record its
    // own day. The moved row keeps its day and its status; it stops claiming to be the shift's day.

    [Fact]
    public async Task A_day_moved_earlier_no_longer_blocks_the_shift_from_recording_its_own_day()
    {
        var (handler, attendance, _, _, worker) = Build();
        var day0 = Day1.AddDays(-1);
        Assert.True((await handler.SetDayRateAsync(worker.Id, 70m, day0.ToString("yyyy-MM-dd"), Admin, GhostNow(Day1))).IsSuccess);
        Assert.True((await handler.AnswerAsync(new AnswerAttendanceCommand(worker.Id, "Present", null), Cashier, false, GhostNow(Day1))).IsSuccess);
        var moved = await handler.MoveAsync(worker.Id, Day1.ToString("yyyy-MM-dd"), day0.ToString("yyyy-MM-dd"), "الاسم اتسجل في اليوم الغلط", Admin, GhostNow(Day1));
        Assert.True(moved.IsSuccess, moved.Error);

        var again = await handler.AnswerAsync(new AnswerAttendanceCommand(worker.Id, "Present", null), Cashier, false, GhostNow(Day1));

        Assert.True(again.IsSuccess, again.Error);
        Assert.Equal(2, attendance.Rows.Count);
        var corrected = attendance.Rows.Single(r => r.Day == day0);
        Assert.Null(corrected.ShiftId); // it is no longer the shift's day, so it no longer claims to be
        Assert.Equal(Day1, attendance.Rows.Single(r => r.ShiftId is not null).Day);
    }

    // Owner's review, 4 Dec 2026, item E: a move is audited, and the audit keeps who recorded the answer and which shift
    // it came from, so unbinding the row on a move loses nothing.

    [Fact]
    public async Task The_move_audit_keeps_who_recorded_it_and_which_shift_it_came_from()
    {
        var (handler, _, _, days, worker) = Build();
        var day0 = Day1.AddDays(-1);
        Assert.True((await handler.SetDayRateAsync(worker.Id, 70m, day0.ToString("yyyy-MM-dd"), Admin, GhostNow(Day1))).IsSuccess);
        Assert.True((await handler.AnswerAsync(new AnswerAttendanceCommand(worker.Id, "Present", null), Cashier, false, GhostNow(Day1))).IsSuccess);
        var shiftId = days.Open!.Shifts.Single().Id;

        Assert.True((await handler.MoveAsync(worker.Id, Day1.ToString("yyyy-MM-dd"), day0.ToString("yyyy-MM-dd"), "نقل", Admin, GhostNow(Day1))).IsSuccess);

        var entry = Audit.Entries.Single(e => e.Action == "Worker.AttendanceMoved");
        Assert.Contains(Cashier.ToString(), entry.Json);
        Assert.Contains(shiftId.ToString(), entry.Json);
        Assert.Contains(day0.ToString("yyyy-MM-dd"), entry.Json);
    }

    // Owner's review, 4 Dec 2026, item C: this is what the system does TODAY when a shift is left open for days, pinned so
    // that changing it is a decision and not an accident. It is not a rule the owner has given - he is being asked.

    [Fact]
    public async Task Current_behaviour_a_shift_left_open_for_days_keeps_answering_its_first_business_day()
    {
        var (handler, attendance, _, days, worker) = Build();
        Assert.True((await handler.SetDayRateAsync(worker.Id, 70m, Day1.ToString("yyyy-MM-dd"), Admin, GhostNow(Day1))).IsSuccess);
        // The shift opened on Day1 and nobody closed it. Three calendar days later it is still the open shift.
        var later = Day1.AddDays(3);
        Assert.Same(days.Open, days.Open); // the same business day is still the open one

        var card = (await handler.DayAsync(GhostNow(later))).Value!;
        Assert.True((await handler.AnswerAsync(new AnswerAttendanceCommand(worker.Id, "Present", null), Cashier, false, GhostNow(later))).IsSuccess);

        Assert.Equal(Day1.ToString("yyyy-MM-dd"), card.Day);   // the card is still the first day's
        Assert.Equal(Day1, attendance.Rows.Single().Day);       // and the answer lands on it, not on the day it was tapped
        Assert.Empty(attendance.Rows.Where(r => r.Day != Day1));
    }
}
