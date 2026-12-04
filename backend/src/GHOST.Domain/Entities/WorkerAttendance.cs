using GHOST.Domain.Common;
using GHOST.Domain.Enums;
using GHOST.Domain.Exceptions;

namespace GHOST.Domain.Entities;

/// <summary>
/// Whether a day-rate worker came on one day. Present counts that day at the rate in force that day; Absent is recorded
/// and adds nothing, and never deducts anything (owner, 4 Dec 2026). One row per worker per day; answering again changes
/// the answer instead of adding a second row, and the row keeps who answered last.
/// The row belongs to the shift it was recorded in (owner, 4 Dec 2026): a shift records one day per person, so a shift open
/// from the evening cannot count one day before the morning cutoff and a second day after it.
/// </summary>
public sealed class WorkerAttendance : BaseEntity
{
    public Guid WorkerId { get; private set; }

    /// <summary>The shift this answer was recorded in. Null only on a correction the admin made with no shift open.</summary>
    public Guid? ShiftId { get; private set; }

    public DateOnly Day { get; private set; }
    public WorkerAttendanceStatus Status { get; private set; }
    public Guid RecordedById { get; private set; }

    private WorkerAttendance()
    {
    }

    public static WorkerAttendance Record(Guid workerId, DateOnly day, WorkerAttendanceStatus status, Guid recordedById, Guid? shiftId)
    {
        var row = new WorkerAttendance { WorkerId = workerId, Day = day, ShiftId = shiftId };
        row.Change(status, recordedById);
        return row;
    }

    /// <summary>
    /// The admin's correction of a wrong day (owner, 4 Dec 2026). Once a shift records one day per person there is no second
    /// row to add, so the row itself moves to the day it belongs to. It keeps its status and who recorded it, and it stops
    /// being bound to the shift: a shift's day is not another day, so a moved row must not go on claiming it - otherwise the
    /// shift could never record the day it actually worked (owner's review, 4 Dec 2026). The audit keeps the shift it came
    /// from. Audited.
    /// </summary>
    public void MoveToDay(DateOnly day, Guid actorId)
    {
        if (actorId == Guid.Empty)
            throw new BusinessRuleValidationException("The acting user is required.");
        if (day == Day)
            return;
        Day = day;
        ShiftId = null;
        MarkAsUpdated();
    }

    public void Change(WorkerAttendanceStatus status, Guid recordedById)
    {
        if (WorkerId == Guid.Empty)
            throw new BusinessRuleValidationException("The worker is required.");
        if (recordedById == Guid.Empty)
            throw new BusinessRuleValidationException("The acting user is required.");
        if (Status != status || RecordedById != recordedById) MarkAsUpdated();
        Status = status;
        RecordedById = recordedById;
    }

    public bool IsPresent => Status == WorkerAttendanceStatus.Present;
}
