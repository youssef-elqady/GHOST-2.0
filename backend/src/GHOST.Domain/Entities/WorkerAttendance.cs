using GHOST.Domain.Common;
using GHOST.Domain.Enums;
using GHOST.Domain.Exceptions;

namespace GHOST.Domain.Entities;

/// <summary>
/// Whether a day-rate worker came on one day. Present counts that day at the rate in force that day; Absent is recorded
/// and adds nothing, and never deducts anything (owner, 4 Dec 2026). One row per worker per day; answering again changes
/// the answer instead of adding a second row, and the row keeps who answered last.
/// </summary>
public sealed class WorkerAttendance : BaseEntity
{
    public Guid WorkerId { get; private set; }
    public DateOnly Day { get; private set; }
    public WorkerAttendanceStatus Status { get; private set; }
    public Guid RecordedById { get; private set; }

    private WorkerAttendance()
    {
    }

    public static WorkerAttendance Record(Guid workerId, DateOnly day, WorkerAttendanceStatus status, Guid recordedById)
    {
        var row = new WorkerAttendance { WorkerId = workerId, Day = day };
        row.Change(status, recordedById);
        return row;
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
