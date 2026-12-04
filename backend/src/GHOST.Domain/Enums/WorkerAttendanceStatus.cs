namespace GHOST.Domain.Enums;

/// <summary>Whether a day-rate worker came on one day. "Not answered" is the absence of a row, not a third stored value.</summary>
public enum WorkerAttendanceStatus
{
    Present = 1,
    Absent = 2
}
