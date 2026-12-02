using GHOST.Domain.Common;
using GHOST.Domain.Exceptions;

namespace GHOST.Domain.Entities;

/// <summary>A monthly salary that applies from a date. History is kept: a new wage never rewrites an older month. Admin only.</summary>
public sealed class WorkerWage : BaseEntity
{
    public Guid WorkerId { get; private set; }
    public decimal MonthlySalary { get; private set; }
    public DateOnly EffectiveFrom { get; private set; }
    public Guid CreatedById { get; private set; }

    private WorkerWage()
    {
    }

    public static WorkerWage Set(Guid workerId, decimal monthlySalary, DateOnly effectiveFrom, Guid createdById)
    {
        if (workerId == Guid.Empty || createdById == Guid.Empty)
            throw new BusinessRuleValidationException("The worker and the acting user are required.");
        if (monthlySalary < 0 || decimal.Round(monthlySalary, 2) != monthlySalary)
            throw new BusinessRuleValidationException("The monthly salary must be zero or more with at most two decimal places.");
        return new WorkerWage { WorkerId = workerId, MonthlySalary = monthlySalary, EffectiveFrom = effectiveFrom, CreatedById = createdById };
    }
}
