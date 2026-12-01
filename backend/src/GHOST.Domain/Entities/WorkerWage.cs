using GHOST.Domain.Common;
using GHOST.Domain.Exceptions;

namespace GHOST.Domain.Entities;

/// <summary>A daily wage that applies from a date. History is kept: a new wage never rewrites an older month. Admin only.</summary>
public sealed class WorkerWage : BaseEntity
{
    public Guid WorkerId { get; private set; }
    public decimal DailyWage { get; private set; }
    public DateOnly EffectiveFrom { get; private set; }
    public Guid CreatedById { get; private set; }

    private WorkerWage()
    {
    }

    public static WorkerWage Set(Guid workerId, decimal dailyWage, DateOnly effectiveFrom, Guid createdById)
    {
        if (workerId == Guid.Empty || createdById == Guid.Empty)
            throw new BusinessRuleValidationException("The worker and the acting user are required.");
        if (dailyWage < 0 || decimal.Round(dailyWage, 2) != dailyWage)
            throw new BusinessRuleValidationException("The daily wage must be zero or more with at most two decimal places.");
        return new WorkerWage { WorkerId = workerId, DailyWage = dailyWage, EffectiveFrom = effectiveFrom, CreatedById = createdById };
    }
}
