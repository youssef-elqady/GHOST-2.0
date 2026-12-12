using GHOST.Domain.Common;
using GHOST.Domain.Exceptions;

namespace GHOST.Domain.Entities;

/// <summary>
/// The amount the admin approves for one staff member for one month (owner, 12 Dec 2026: "المبلغ المعتمد هو رقم شهري
/// يدخله الأدمن"). It wins over the standing salary term and over the wage on the worker card, so one month can carry its
/// own figure without rewriting the months around it. One row per person per month; the row is edited only for a month
/// that has not been settled yet, and the edit is stamped on the row itself.
/// </summary>
public sealed class StaffSalaryMonth : BaseEntity
{
    public Guid StaffUserId { get; private set; }

    /// <summary>The first day of the month the amount belongs to.</summary>
    public DateOnly Month { get; private set; }

    public decimal ApprovedAmount { get; private set; }

    public Guid CreatedById { get; private set; }

    private StaffSalaryMonth()
    {
    }

    public static StaffSalaryMonth Set(Guid staffUserId, DateOnly month, decimal approvedAmount, Guid createdById)
    {
        if (staffUserId == Guid.Empty)
            throw new BusinessRuleValidationException("A monthly amount needs a staff member.");
        if (createdById == Guid.Empty)
            throw new BusinessRuleValidationException("The acting user is required.");
        if (month.Day != 1)
            throw new BusinessRuleValidationException("The month must be the first day of a month.");
        if (approvedAmount < 0 || decimal.Round(approvedAmount, 2) != approvedAmount)
            throw new BusinessRuleValidationException("The approved amount must be zero or more with at most two decimal places.");

        return new StaffSalaryMonth
        {
            StaffUserId = staffUserId,
            Month = month,
            ApprovedAmount = approvedAmount,
            CreatedById = createdById
        };
    }

    /// <summary>Corrects the amount of a month that has not been paid yet. Returns the amount it had before, for the audit row.</summary>
    public decimal Change(decimal approvedAmount)
    {
        if (approvedAmount < 0 || decimal.Round(approvedAmount, 2) != approvedAmount)
            throw new BusinessRuleValidationException("The approved amount must be zero or more with at most two decimal places.");
        var before = ApprovedAmount;
        ApprovedAmount = approvedAmount;
        MarkAsUpdated();
        return before;
    }
}
