using GHOST.Domain.Common;
using GHOST.Domain.Exceptions;

namespace GHOST.Domain.Entities;

public enum StaffTaskStatus
{
    Open = 0,
    Done = 1,
    Cancelled = 2
}

/// <summary>
/// A job the Admin gives to one staff member (for example "count the fridge"). It has no money in it. The staff member marks it
/// done, the Admin can cancel it while it is open, and a closed task never changes again.
/// </summary>
public sealed class StaffTask : BaseEntity
{
    public const int MaxTitleLength = 120;
    public const int MaxDetailsLength = 1000;
    public const int MaxNoteLength = 500;

    public Guid AssignedToId { get; private set; }

    public Guid CreatedById { get; private set; }

    public string Title { get; private set; } = string.Empty;

    public string? Details { get; private set; }

    public DateOnly? DueDate { get; private set; }

    public StaffTaskStatus Status { get; private set; }

    public DateTimeOffset? ClosedAt { get; private set; }

    public string? DoneNote { get; private set; }

    private StaffTask()
    {
    }

    public static StaffTask Create(Guid assignedToId, Guid createdById, string title, string? details, DateOnly? dueDate)
    {
        if (assignedToId == Guid.Empty)
            throw new BusinessRuleValidationException("A task needs a staff member.");
        var cleanTitle = (title ?? string.Empty).Trim();
        if (cleanTitle.Length == 0)
            throw new BusinessRuleValidationException("A task needs a title.");
        if (cleanTitle.Length > MaxTitleLength)
            throw new BusinessRuleValidationException($"The task title cannot be longer than {MaxTitleLength} characters.");
        var cleanDetails = string.IsNullOrWhiteSpace(details) ? null : details.Trim();
        if (cleanDetails is { Length: > MaxDetailsLength })
            throw new BusinessRuleValidationException($"The task details cannot be longer than {MaxDetailsLength} characters.");

        return new StaffTask
        {
            AssignedToId = assignedToId,
            CreatedById = createdById,
            Title = cleanTitle,
            Details = cleanDetails,
            DueDate = dueDate,
            Status = StaffTaskStatus.Open
        };
    }

    public void MarkDone(string? note)
    {
        EnsureOpen();
        var clean = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
        if (clean is { Length: > MaxNoteLength })
            throw new BusinessRuleValidationException($"The note cannot be longer than {MaxNoteLength} characters.");
        Status = StaffTaskStatus.Done;
        DoneNote = clean;
        ClosedAt = GhostClock.UtcNow;
        MarkAsUpdated();
    }

    public void Cancel()
    {
        EnsureOpen();
        Status = StaffTaskStatus.Cancelled;
        ClosedAt = GhostClock.UtcNow;
        MarkAsUpdated();
    }

    private void EnsureOpen()
    {
        if (Status != StaffTaskStatus.Open)
            throw new BusinessRuleValidationException("This task is already closed.");
    }
}
