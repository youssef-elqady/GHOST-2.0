using GHOST.Domain.Common;
using GHOST.Domain.Exceptions;

namespace GHOST.Domain.Entities;

/// <summary>
/// A fixed rate for one working day, in force from a date (owner, 4 Dec 2026: Mahmoud Sabry's day is 70 EGP). History is
/// kept the same way as the monthly wage: a new rate starts on a date and never rewrites a day already earned.
/// </summary>
public sealed class WorkerDayRate : BaseEntity
{
    public Guid WorkerId { get; private set; }
    public decimal DailyRate { get; private set; }
    public DateOnly EffectiveFrom { get; private set; }
    public Guid CreatedById { get; private set; }

    private WorkerDayRate()
    {
    }

    public static WorkerDayRate Set(Guid workerId, decimal dailyRate, DateOnly effectiveFrom, Guid createdById)
    {
        if (workerId == Guid.Empty || createdById == Guid.Empty)
            throw new BusinessRuleValidationException("The worker and the acting user are required.");
        if (dailyRate <= 0 || decimal.Round(dailyRate, 2) != dailyRate)
            throw new BusinessRuleValidationException("The day rate must be more than zero with at most two decimal places.");
        return new WorkerDayRate { WorkerId = workerId, DailyRate = dailyRate, EffectiveFrom = effectiveFrom, CreatedById = createdById };
    }
}
