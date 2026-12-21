using System.Text.Json;
using GHOST.Application.Abstractions.Auditing;
using GHOST.Application.Abstractions.Persistence;
using GHOST.Application.Common.Exceptions;
using GHOST.Application.Common.Result;
using GHOST.Application.Reports;
using GHOST.Domain.Common;
using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Domain.Exceptions;

namespace GHOST.Application.Workers;

/// <summary>
/// One person on the day's card. The card asks one question - did he come - and the answer is what it carries.
/// The day rate is a pay figure and pay is the Admin's (owner, 4 Dec 2026 and 20 Dec 2026): it is not in this payload at
/// all, for any caller, rather than blanked per role. The Admin reads the rates beside the card from the Admin-only
/// <see cref="AttendanceRateDto"/> read, and the month's earned figure still comes from the same rate row.
/// </summary>
public sealed record AttendanceRowDto(Guid WorkerId, string Name, string Status, string? AnsweredByName, DateTimeOffset? AnsweredAt);

/// <summary>
/// The day rate in force on one day, per person - the Admin's own read, kept apart from the card so the payload a cashier
/// fetches never carries a wage (owner, 20 Dec 2026: "restore the column from a separate Admin-only source").
/// </summary>
public sealed record AttendanceRateDto(Guid WorkerId, decimal DailyRate);

/// <summary>
/// The card itself: the venue day it belongs to, whether a shift is open, whether the card may show yet, and one row per
/// day-rate worker. <paramref name="Available"/> is the owner's 20:00 rule (4 Dec 2026): the card appears from eight in the
/// evening while a shift is open, and stays until the person answers.
/// </summary>
public sealed record AttendanceDayDto(string Day, bool ShiftOpen, bool Available, int Unanswered, IReadOnlyList<AttendanceRowDto> Rows);

public sealed record AnswerAttendanceCommand(Guid WorkerId, string? Status, string? Day);

/// <summary>
/// Attendance on a fixed day rate (owner, 4 Dec 2026): every worker on a day rate is asked once a day, around 6-7 in the
/// evening, whether they came. حاضر counts that day at the rate in force on that day and goes into his money; مجاش is
/// recorded and adds nothing, and never deducts anything. The card belongs to the venue's business day, so a shift that
/// runs past midnight does not put the answer on the wrong day, and it is pinned on the screen while a shift is open until
/// every day-rate worker is answered (owner, 4 Dec 2026). A day nobody answered stays unanswered and adds nothing; the
/// admin can still answer it later. Staff answer the current day; the admin can also fill in an earlier day.
/// </summary>
public sealed class AttendanceHandler
{
    private readonly IAttendanceStore _attendance;
    private readonly IWorkerStore _workers;
    private readonly IBusinessDayRepository _businessDays;
    private readonly IStaffNameLookup _names;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IAuditTrail _audit;

    public AttendanceHandler(
        IAttendanceStore attendance,
        IWorkerStore workers,
        IBusinessDayRepository businessDays,
        IStaffNameLookup names,
        IUnitOfWork unitOfWork,
        IAuditTrail audit)
    {
        _attendance = attendance;
        _workers = workers;
        _businessDays = businessDays;
        _names = names;
        _unitOfWork = unitOfWork;
        _audit = audit;
    }

    /// <summary>After this hour a shift left open overnight no longer owns yesterday: it is a shift nobody closed.</summary>
    public const int OvernightCutoffHour = 6;

    /// <summary>
    /// The venue hour the day's card appears at (owner, 4 Dec 2026: 8 or 9 in the evening, and the admin picked 8). The
    /// card shows from here on while a shift is open and stays until the person answers; it never disappears at a cutoff, so
    /// someone who opens the screen at 23:00 still finds it waiting. The hour decides nothing about the day: the mark
    /// follows the shift it is recorded in.
    /// </summary>
    public const int CardAppearsAtHour = 20;

    /// <summary>The venue's calendar day right now, in Cairo.</summary>
    public static DateOnly CalendarDay(DateTimeOffset now) => ReportDays.LocalDay(now, ReportDays.Cairo());

    /// <summary>
    /// The day an answer belongs to (review P1-1). The open business day while it is still current: the same calendar day,
    /// or one night behind before the morning cutoff, so a shift that runs past midnight keeps its evening's day. A business
    /// day left open for longer than that is stale, and today's answer goes to today instead of silently landing on an old
    /// day - which is how a tap used to credit yesterday and, worse, rewrite an answer that was already there.
    /// </summary>
    public async Task<DateOnly> CurrentDayAsync(DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        var calendar = CalendarDay(now);
        if (await _businessDays.GetOpenAsync(cancellationToken) is { } open)
        {
            // Owner (4 Dec 2026): the mark follows the shift it is recorded in. One shift is one day, so the day is the
            // shift's business day whatever the clock says when the tap comes - an evening's shift answered at noon the
            // next day still counts the evening's day, instead of landing on a day that is not the shift's day.
            if (open.Shifts.Any(shift => shift.Status == ShiftStatus.Open))
                return open.BusinessDate;
            if (open.BusinessDate == calendar)
                return calendar;
            var localHour = TimeZoneInfo.ConvertTime(now, ReportDays.Cairo()).Hour;
            if (open.BusinessDate == calendar.AddDays(-1) && localHour < OvernightCutoffHour)
                return open.BusinessDate;
        }
        return calendar;
    }

    /// <summary>The card only exists on a day a shift was opened: no shift, nothing to answer.</summary>
    public async Task<bool> ShiftIsOpenAsync(CancellationToken cancellationToken = default)
        => await _businessDays.GetOpenAsync(cancellationToken) is not null;

    /// <summary>The one open shift, or null. The venue keeps one treasury, so there is never more than one.</summary>
    private async Task<Shift?> OpenShiftAsync(CancellationToken cancellationToken)
        => (await _businessDays.GetOpenWithShiftsAsync(cancellationToken))?.Shifts.FirstOrDefault(s => s.Status == ShiftStatus.Open);

    public async Task<Result<AttendanceDayDto>> DayAsync(DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        var day = await CurrentDayAsync(now, cancellationToken);
        return Result<AttendanceDayDto>.Success(await BuildAsync(day, now, cancellationToken, onlyUnanswered: true));
    }

    /// <summary>One day for the admin: the same rows, for any date the admin picks.</summary>
    public async Task<Result<AttendanceDayDto>> DayForAdminAsync(string? day, DateTimeOffset now, CancellationToken cancellationToken = default)
    {        if (!TryParseDay(day, out var wanted))
            return Result<AttendanceDayDto>.Failure("The date must look like 2026-12-04.");
        return Result<AttendanceDayDto>.Success(await BuildAsync(wanted, now, cancellationToken));
    }

    /// <summary>
    /// Admin only: the day rate in force on a day, per person on the card. Kept apart from the card's own payload because
    /// pay figures are the Admin's (owner, 20 Dec 2026): the card a cashier reads carries no wage, and this read does.
    /// With no day it answers for the same venue day the card is on.
    /// </summary>
    public async Task<Result<IReadOnlyList<AttendanceRateDto>>> RatesAsync(
        string? day, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        DateOnly wanted;
        if (string.IsNullOrWhiteSpace(day))
            wanted = await CurrentDayAsync(now, cancellationToken);
        else if (!TryParseDay(day, out wanted))
            return Result<IReadOnlyList<AttendanceRateDto>>.Failure("The date must look like 2026-12-04.");

        var rates = await _attendance.DayRatesAsync(wanted, cancellationToken);
        var rows = new List<AttendanceRateDto>();
        foreach (var worker in await _workers.ListActiveAsync(cancellationToken))
            if (RateOn(rates, worker.Id, wanted) is { } rate)
                rows.Add(new AttendanceRateDto(worker.Id, rate));
        return Result<IReadOnlyList<AttendanceRateDto>>.Success(rows);
    }

    private async Task<AttendanceDayDto> BuildAsync(DateOnly day, DateTimeOffset now, CancellationToken cancellationToken, bool onlyUnanswered = false)
    {
        var workers = await _workers.ListActiveAsync(cancellationToken);
        var rates = await _attendance.DayRatesAsync(day, cancellationToken);
        var answered = (await _attendance.AttendanceAsync(day, day.AddDays(1), cancellationToken)).ToDictionary(a => a.WorkerId);
        var rows = new List<AttendanceRowDto>();
        foreach (var worker in workers)
        {
            var rate = RateOn(rates, worker.Id, day);
            if (rate is null) continue; // not on a day rate: the monthly salary path owns this person
            answered.TryGetValue(worker.Id, out var row);
            rows.Add(new AttendanceRowDto(
                worker.Id, worker.Name,
                row is null ? "NotAnswered" : row.IsPresent ? "Present" : "Absent",
                row is null ? null : await _names.GetNameAsync(row.RecordedById, cancellationToken),
                row?.UpdatedAt ?? row?.CreatedAt));
        }
        // Youssef, 4 Dec 2026: once a person is recorded حاضر or مجاش their row leaves the card at once, and a day with
        // nobody left unanswered shows no card at all. The admin's own day view is not filtered - there he is reading what
        // was recorded, which is the whole point of asking for a past day.
        if (onlyUnanswered) rows = rows.Where(r => r.Status == "NotAnswered").ToList();
        var shiftOpen = await ShiftIsOpenAsync(cancellationToken);
        // Owner (4 Dec 2026): eight in the evening, while a shift is open, and then it stays. A shift that opens later than
        // that shows the card with itself, because the hour is already past eight. The hour is read on the venue clock and
        // it only decides whether the card shows: the day is decided by the shift.
        var venueHour = TimeZoneInfo.ConvertTime(now, ReportDays.Cairo()).Hour;
        // Past midnight the same shift is still open and still waiting for the answer: that day's eight o'clock has already
        // passed, so the card stays up instead of falling off at 00:00 (owner's review, 4 Dec 2026).
        var pastTheHour = venueHour >= CardAppearsAtHour || CalendarDay(now) > day;
        var available = shiftOpen && pastTheHour;
        return new AttendanceDayDto(day.ToString("yyyy-MM-dd"), shiftOpen, available, rows.Count(r => r.Status == "NotAnswered"), rows);
    }

    /// <summary>The rate in force on a day. One implementation, in WorkerPay, so the balance and the card cannot disagree.</summary>
    public static decimal? RateOn(IReadOnlyList<WorkerDayRate> rates, Guid workerId, DateOnly day)
        => WorkerPay.RateOn(rates, workerId, day);

    public async Task<Result<AttendanceRowDto>> AnswerAsync(AnswerAttendanceCommand command, Guid actorUserId, bool actorIsAdmin, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        if (actorUserId == Guid.Empty)
            return Result<AttendanceRowDto>.Failure("The acting user is required.");
        if (!TryParseStatus(command.Status, out var status))
            return Result<AttendanceRowDto>.Failure("The answer must be Present or Absent.");
        var worker = await _workers.GetAsync(command.WorkerId, cancellationToken);
        if (worker is null || !worker.IsActive)
            return Result<AttendanceRowDto>.Failure("The worker was not found.");

        var today = await CurrentDayAsync(now, cancellationToken);
        // "Has not happened yet" is measured against the calendar, not the open business day: a shift nobody closed must not
        // make today look like the future and refuse the admin's correction for it (review P1-1).
        var calendar = CalendarDay(now);
        var day = today;
        if (!string.IsNullOrWhiteSpace(command.Day) && TryParseDay(command.Day, out var wanted) && wanted != today)
        {
            // Answering another day is a correction: only the admin may, and never for a day that has not happened yet.
            if (!actorIsAdmin)
                return Result<AttendanceRowDto>.Failure("Only the Admin can answer for another day.");
            if (wanted > calendar)
                return Result<AttendanceRowDto>.Failure("A day that has not happened yet cannot be answered.");
            day = wanted;
        }
        else if (!string.IsNullOrWhiteSpace(command.Day) && !TryParseDay(command.Day, out _))
            return Result<AttendanceRowDto>.Failure("The date must look like 2026-12-04.");

        var openShift = await OpenShiftAsync(cancellationToken);
        if (day == today && !actorIsAdmin && openShift is null)
            return Result<AttendanceRowDto>.Failure("Open a shift first: attendance belongs to the day a shift is open.");
        // The shift binds a live answer: the day being answered now is the day that shift is working. A correction of another
        // day is not that shift's day, so it is recorded unbound and only the one-row-per-day rule applies to it.
        var shift = day == today ? openShift : null;
        var rate = RateOn(await _attendance.DayRatesAsync(day, cancellationToken), worker.Id, day);
        if (rate is null)
            return Result<AttendanceRowDto>.Failure("This person is not on a day rate.");
        if (status == WorkerAttendanceStatus.Present && day > calendar)
            return Result<AttendanceRowDto>.Failure("A day that has not happened yet cannot be counted.");

        try
        {
            var existing = await _attendance.GetAttendanceAsync(worker.Id, day, cancellationToken);
            // Owner (5 Dec 2026): the staff member records حاضر or مجاش from the card; the admin does not record, he sees the
            // state and corrects an answer that is already there. One exception, his words at 23:15 the same night ("الأدمن
            // يضيف يوم ناقص لو الستاف مردش"): when staff never answered for a day that has passed, the admin may add it. A
            // day staff answered stays staff-recorded and the admin only corrects it. The open day itself is never the
            // admin's to record: staff can still answer it.
            if (existing is null && actorIsAdmin && day >= today)
                return Result<AttendanceRowDto>.Failure("Only staff record attendance for the open day. The Admin can add a day that has passed with no answer, or change an answer already recorded.");
            if (shift is not null)
            {
                // Owner (4 Dec 2026): one shift records one day per person. A shift open from the evening answers the
                // evening's day before the morning cutoff and the new calendar day after it, so the same shift could count
                // two days for one night's work - marked 05:50 and again 06:10. That second mark is refused here.
                var sameShift = await _attendance.GetAttendanceForShiftAsync(worker.Id, shift.Id, cancellationToken);
                if (sameShift is not null && sameShift.Day != day)
                    return Result<AttendanceRowDto>.Failure("This shift already recorded a day for this worker. One shift is one day; the admin can move the day if it is wrong.");
                if (existing is not null && existing.ShiftId is { } otherShift && otherShift != shift.Id)
                    return Result<AttendanceRowDto>.Failure("This worker already has a day recorded for that day.");
            }
            // Owner (4 Dec 2026): staff pick once and cannot change it; only the admin corrects.
            if (existing is not null && !actorIsAdmin)
                return Result<AttendanceRowDto>.Failure("The answer is already recorded. Only the Admin can change it.");
            if (existing is null)
            {
                existing = WorkerAttendance.Record(worker.Id, day, status, actorUserId, shift?.Id);
                await _attendance.AddAttendanceAsync(existing, cancellationToken);
            }
            else existing.Change(status, actorUserId);
            _audit.Record(actorUserId, "Worker.AttendanceAnswered", "Worker", worker.Id.ToString(),
                JsonSerializer.Serialize(new { day = day.ToString("yyyy-MM-dd"), status = status.ToString(), rate }));
            await _unitOfWork.SaveChangesAsync(cancellationToken);
            return Result<AttendanceRowDto>.Success(new AttendanceRowDto(
                worker.Id, worker.Name, status.ToString(), await _names.GetNameAsync(actorUserId, cancellationToken), now));
        }
        catch (BusinessRuleValidationException ex) { return Result<AttendanceRowDto>.Failure(ex.Message); }
        catch (PersistenceConflictException) { return Result<AttendanceRowDto>.Failure("Another answer was saved at the same moment. Refresh and try again."); }
    }

    /// <summary>
    /// Admin only. Moves a recorded day to the day it belongs to (owner, 4 Dec 2026). With one row per shift there is no
    /// second row to add, so a wrong day is corrected by moving the row itself: it keeps the shift that recorded it, the
    /// money follows the day it lands on, and the move is audited with the reason the admin typed.
    /// </summary>
    public async Task<Result<AttendanceRowDto>> MoveAsync(
        Guid workerId, string? fromDay, string? toDay, string? reason, Guid adminUserId, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        if (adminUserId == Guid.Empty)
            return Result<AttendanceRowDto>.Failure("The acting user is required.");
        if (!TryParseDay(fromDay, out var from))
            return Result<AttendanceRowDto>.Failure("The date must look like 2026-12-04.");
        if (!TryParseDay(toDay, out var to))
            return Result<AttendanceRowDto>.Failure("The date must look like 2026-12-04.");
        var worker = await _workers.GetAsync(workerId, cancellationToken);
        if (worker is null || !worker.IsActive)
            return Result<AttendanceRowDto>.Failure("The worker was not found.");
        if (to > CalendarDay(now))
            return Result<AttendanceRowDto>.Failure("A day that has not happened yet cannot be answered.");
        if (from == to)
            return Result<AttendanceRowDto>.Failure("Pick a different day to move the answer to.");

        var row = await _attendance.GetAttendanceAsync(worker.Id, from, cancellationToken);
        if (row is null)
            return Result<AttendanceRowDto>.Failure("No attendance was recorded for that day.");
        if (await _attendance.GetAttendanceAsync(worker.Id, to, cancellationToken) is not null)
            return Result<AttendanceRowDto>.Failure("This worker already has a day recorded for that day.");
        var rate = RateOn(await _attendance.DayRatesAsync(to, cancellationToken), worker.Id, to);
        if (rate is null)
            return Result<AttendanceRowDto>.Failure("This person is not on a day rate on that day.");

        try
        {
            // Read before the move: it clears the shift binding, and the audit has to keep what it was.
            var recordedBy = row.RecordedById;
            var shiftItCameFrom = row.ShiftId;
            row.MoveToDay(to, adminUserId);
            _audit.Record(adminUserId, "Worker.AttendanceMoved", "Worker", worker.Id.ToString(),
                JsonSerializer.Serialize(new
                {
                    from = from.ToString("yyyy-MM-dd"),
                    to = to.ToString("yyyy-MM-dd"),
                    status = row.Status.ToString(),
                    recordedBy,
                    shiftId = shiftItCameFrom,
                    reason = reason?.Trim(),
                }));
            await _unitOfWork.SaveChangesAsync(cancellationToken);
            return Result<AttendanceRowDto>.Success(new AttendanceRowDto(
                worker.Id, worker.Name, row.Status.ToString(), await _names.GetNameAsync(adminUserId, cancellationToken), now));
        }
        catch (BusinessRuleValidationException ex) { return Result<AttendanceRowDto>.Failure(ex.Message); }
        catch (PersistenceConflictException) { return Result<AttendanceRowDto>.Failure("Another answer was saved at the same moment. Refresh and try again."); }
    }

    /// <summary>Admin only. A new rate starts on a date and never rewrites an earlier one.</summary>
    /// <summary>
    /// Admin only. Ends a day rate on a date: that day is still paid at the rate, the days after it are not, and the
    /// monthly salary takes over. Owner, 7 Dec 2026: without this a rate stood for every day after it, so a salary set
    /// afterwards was never paid on any screen. No row is rewritten and nothing already settled changes.
    /// </summary>
    public async Task<Result<bool>> EndDayRateAsync(Guid workerId, string? endsOn, Guid adminUserId, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        if (adminUserId == Guid.Empty)
            return Result<bool>.Failure("The acting user is required.");
        if (!TryParseDay(endsOn, out var lastDay))
            return Result<bool>.Failure("The date must look like 2026-12-31.");
        var worker = await _workers.GetAsync(workerId, cancellationToken);
        if (worker is null || !worker.IsActive)
            return Result<bool>.Failure("The worker was not found.");
        if (lastDay < CalendarDay(now))
            return Result<bool>.Failure("A day already paid keeps its rate. Pick today or a later date to end it.");
        var rates = await _attendance.DayRatesAsync(lastDay, cancellationToken);
        var inForce = rates.Where(r => r.WorkerId == workerId && r.PaysFor(lastDay)).OrderBy(r => r.EffectiveFrom).LastOrDefault();
        if (inForce is null)
            return Result<bool>.Failure("This person is not on a day rate on that day.");
        if (inForce.EndsOn is { } already && already == lastDay)
            return Result<bool>.Failure("The day rate already ends on that date.");
        // The store hands back untracked rows for a list read, so the one row to change is read again on the tracker.
        var rate = await _attendance.GetDayRateStartingAsync(workerId, inForce.EffectiveFrom, cancellationToken);
        if (rate is null)
            return Result<bool>.Failure("The day rate changed at the same moment. Refresh and try again.");
        try
        {
            var before = rate.End(lastDay, adminUserId);
            _audit.Record(adminUserId, "Worker.DayRateEnded", "Worker", workerId.ToString(),
                JsonSerializer.Serialize(new { endsOn = lastDay.ToString("yyyy-MM-dd"), effectiveFrom = rate.EffectiveFrom.ToString("yyyy-MM-dd"), dailyRate = rate.DailyRate, before = before?.ToString("yyyy-MM-dd") }));
            await _unitOfWork.SaveChangesAsync(cancellationToken);
        }
        catch (BusinessRuleValidationException ex) { return Result<bool>.Failure(ex.Message); }
        catch (PersistenceConflictException) { return Result<bool>.Failure("The rate changed at the same moment. Refresh and try again."); }
        return Result<bool>.Success(true);
    }

    public async Task<Result<bool>> SetDayRateAsync(Guid workerId, decimal dailyRate, string? effectiveFrom, Guid adminUserId, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        if (adminUserId == Guid.Empty)
            return Result<bool>.Failure("The acting user is required.");
        if (!TryParseDay(effectiveFrom, out var from))
            return Result<bool>.Failure("The date must look like 2026-12-04.");
        var worker = await _workers.GetAsync(workerId, cancellationToken);
        if (worker is null || !worker.IsActive)
            return Result<bool>.Failure("The worker was not found.");
        if (await _attendance.GetDayRateStartingAsync(workerId, from, cancellationToken) is { } sameDate)
        {
            // A typo on the day the rate was entered must be fixable (review P1-3): a rate can be corrected while the day it
            // starts on is today or later. A day already settled keeps the rate it was paid at - history is never rewritten.
            if (from < CalendarDay(now))
                return Result<bool>.Failure("A day rate already starts on that date. Pick a later date; history is never rewritten.");
            try
            {
                var before = sameDate.Correct(dailyRate, adminUserId);
                _audit.Record(adminUserId, "Worker.DayRateCorrected", "Worker", workerId.ToString(),
                    JsonSerializer.Serialize(new { day = from.ToString("yyyy-MM-dd"), before, dailyRate }));
                await _unitOfWork.SaveChangesAsync(cancellationToken);
                return Result<bool>.Success(true);
            }
            catch (BusinessRuleValidationException ex) { return Result<bool>.Failure(ex.Message); }
            catch (PersistenceConflictException) { return Result<bool>.Failure("The rate changed at the same moment. Refresh and try again."); }
        }
        try
        {
            await _attendance.AddDayRateAsync(WorkerDayRate.Set(workerId, dailyRate, from, adminUserId), cancellationToken);
            _audit.Record(adminUserId, "Worker.DayRateSet", "Worker", workerId.ToString(),
                JsonSerializer.Serialize(new { dailyRate, effectiveFrom = from.ToString("yyyy-MM-dd") }));
            await _unitOfWork.SaveChangesAsync(cancellationToken);
        }
        catch (BusinessRuleValidationException ex) { return Result<bool>.Failure(ex.Message); }
        catch (PersistenceConflictException) { return Result<bool>.Failure("A day rate already starts on that date. Refresh and try again."); }
        return Result<bool>.Success(true);
    }

    /// <summary>What a day-rate worker earned in one month: every present day at the rate in force on that day.</summary>
    public async Task<decimal> EarnedInMonthAsync(Guid workerId, DateOnly first, CancellationToken cancellationToken = default)
    {
        var next = first.AddMonths(1);
        var rates = await _attendance.DayRatesAsync(next.AddDays(-1), cancellationToken);
        var present = (await _attendance.AttendanceAsync(first, next, cancellationToken)).Where(a => a.WorkerId == workerId && a.IsPresent);
        return WorkerPay.EarnedByAttendance(rates, present, workerId);
    }

    private static bool TryParseDay(string? text, out DateOnly day)
        => DateOnly.TryParseExact(text?.Trim(), "yyyy-MM-dd", out day);

    private static bool TryParseStatus(string? text, out WorkerAttendanceStatus status)
    {
        status = WorkerAttendanceStatus.Present;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var t = text.Trim();
        if (t.Equals("Present", StringComparison.OrdinalIgnoreCase) || t == "حاضر") return true;
        if (t.Equals("Absent", StringComparison.OrdinalIgnoreCase) || t == "مجاش") { status = WorkerAttendanceStatus.Absent; return true; }
        return false;
    }
}
