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

/// <summary>One worker on the day's attendance card. Status is Present, Absent, or NotAnswered when nobody has answered yet.</summary>
public sealed record AttendanceRowDto(Guid WorkerId, string Name, decimal DayRate, string Status, string? AnsweredByName, DateTimeOffset? AnsweredAt);

/// <summary>The card itself: the venue day it belongs to, whether a shift is open (the card only shows then), and one row per day-rate worker.</summary>
public sealed record AttendanceDayDto(string Day, bool ShiftOpen, int Unanswered, IReadOnlyList<AttendanceRowDto> Rows);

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

    public async Task<Result<AttendanceDayDto>> DayAsync(DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        var day = await CurrentDayAsync(now, cancellationToken);
        return Result<AttendanceDayDto>.Success(await BuildAsync(day, now, cancellationToken, onlyUnanswered: true));
    }

    /// <summary>One day for the admin: the same rows, for any date the admin picks.</summary>
    public async Task<Result<AttendanceDayDto>> DayForAdminAsync(string? day, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        if (!TryParseDay(day, out var wanted))
            return Result<AttendanceDayDto>.Failure("The date must look like 2026-12-04.");
        return Result<AttendanceDayDto>.Success(await BuildAsync(wanted, now, cancellationToken));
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
                worker.Id, worker.Name, rate.Value,
                row is null ? "NotAnswered" : row.IsPresent ? "Present" : "Absent",
                row is null ? null : await _names.GetNameAsync(row.RecordedById, cancellationToken),
                row?.UpdatedAt ?? row?.CreatedAt));
        }
        // Youssef, 4 Dec 2026: once a person is recorded حاضر or مجاش their row leaves the card at once, and a day with
        // nobody left unanswered shows no card at all. The admin's own day view is not filtered - there he is reading what
        // was recorded, which is the whole point of asking for a past day.
        if (onlyUnanswered) rows = rows.Where(r => r.Status == "NotAnswered").ToList();
        return new AttendanceDayDto(day.ToString("yyyy-MM-dd"), await ShiftIsOpenAsync(cancellationToken), rows.Count(r => r.Status == "NotAnswered"), rows);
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

        if (day == today && !actorIsAdmin && !await ShiftIsOpenAsync(cancellationToken))
            return Result<AttendanceRowDto>.Failure("Open a shift first: attendance belongs to the day a shift is open.");
        var rate = RateOn(await _attendance.DayRatesAsync(day, cancellationToken), worker.Id, day);
        if (rate is null)
            return Result<AttendanceRowDto>.Failure("This person is not on a day rate.");
        if (status == WorkerAttendanceStatus.Present && day > calendar)
            return Result<AttendanceRowDto>.Failure("A day that has not happened yet cannot be counted.");

        try
        {
            var existing = await _attendance.GetAttendanceAsync(worker.Id, day, cancellationToken);
            if (existing is null)
            {
                existing = WorkerAttendance.Record(worker.Id, day, status, actorUserId);
                await _attendance.AddAttendanceAsync(existing, cancellationToken);
            }
            else existing.Change(status, actorUserId);
            _audit.Record(actorUserId, "Worker.AttendanceAnswered", "Worker", worker.Id.ToString(),
                JsonSerializer.Serialize(new { day = day.ToString("yyyy-MM-dd"), status = status.ToString(), rate }));
            await _unitOfWork.SaveChangesAsync(cancellationToken);
            return Result<AttendanceRowDto>.Success(new AttendanceRowDto(
                worker.Id, worker.Name, rate.Value, status.ToString(), await _names.GetNameAsync(actorUserId, cancellationToken), GhostClock.UtcNow));
        }
        catch (BusinessRuleValidationException ex) { return Result<AttendanceRowDto>.Failure(ex.Message); }
        catch (PersistenceConflictException) { return Result<AttendanceRowDto>.Failure("Another answer was saved at the same moment. Refresh and try again."); }
    }

    /// <summary>Admin only. A new rate starts on a date and never rewrites an earlier one.</summary>
    public async Task<Result<bool>> SetDayRateAsync(Guid workerId, decimal dailyRate, string? effectiveFrom, Guid adminUserId, CancellationToken cancellationToken = default)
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
            if (from < CalendarDay(GhostClock.UtcNow))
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
