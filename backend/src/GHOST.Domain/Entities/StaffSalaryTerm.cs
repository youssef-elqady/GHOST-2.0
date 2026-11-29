using GHOST.Domain.Common;
using GHOST.Domain.Exceptions;

namespace GHOST.Domain.Entities;

/// <summary>
/// A staff member's monthly salary, effective from a date. Terms are appended, never edited, so a raise keeps its history
/// and the salary of any past month can still be explained.
/// </summary>
public sealed class StaffSalaryTerm : BaseEntity
{
    public Guid StaffUserId { get; private set; }

    public decimal MonthlyAmount { get; private set; }

    public DateOnly EffectiveFrom { get; private set; }

    public Guid CreatedById { get; private set; }

    private StaffSalaryTerm()
    {
    }

    public static StaffSalaryTerm Set(Guid staffUserId, decimal monthlyAmount, DateOnly effectiveFrom, Guid createdById)
    {
        if (staffUserId == Guid.Empty)
            throw new BusinessRuleValidationException("A salary needs a staff member.");
        if (monthlyAmount < 0)
            throw new BusinessRuleValidationException("A monthly salary cannot be negative.");

        return new StaffSalaryTerm
        {
            StaffUserId = staffUserId,
            MonthlyAmount = decimal.Round(monthlyAmount, 2, MidpointRounding.AwayFromZero),
            EffectiveFrom = effectiveFrom,
            CreatedById = createdById
        };
    }
}
