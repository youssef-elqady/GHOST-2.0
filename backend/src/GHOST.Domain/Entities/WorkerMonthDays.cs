using GHOST.Domain.Common;
using GHOST.Domain.Exceptions;

namespace GHOST.Domain.Entities;

/// <summary>Days a worker worked in one month, entered by the admin. Earned = the wage in force x these days.</summary>
public sealed class WorkerMonthDays : BaseEntity
{
    public Guid WorkerId { get; private set; }
    /// <summary>First day of the month.</summary>
    public DateOnly Month { get; private set; }
    public decimal DaysWorked { get; private set; }
    public Guid UpdatedById { get; private set; }

    private WorkerMonthDays()
    {
    }

    public static WorkerMonthDays Create(Guid workerId, DateOnly month, decimal days, Guid byId)
    {
        var row = new WorkerMonthDays { WorkerId = workerId, Month = new DateOnly(month.Year, month.Month, 1) };
        row.Set(days, byId);
        return row;
    }

    public void Set(decimal days, Guid byId)
    {
        if (byId == Guid.Empty)
            throw new BusinessRuleValidationException("The acting user is required.");
        if (days < 0 || days > 31 || decimal.Round(days, 1) != days)
            throw new BusinessRuleValidationException("Days worked must be between 0 and 31 (half days allowed).");
        DaysWorked = days;
        UpdatedById = byId;
        MarkAsUpdated();
    }
}
