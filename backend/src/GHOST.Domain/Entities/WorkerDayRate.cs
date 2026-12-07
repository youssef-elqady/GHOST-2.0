using GHOST.Domain.Common;
using GHOST.Domain.Exceptions;

namespace GHOST.Domain.Entities;

/// <summary>
/// A fixed rate for one working day, in force from a date (owner, 4 Dec 2026: Mahmoud Sabry's day is 70 EGP). History is
/// kept the same way as the monthly wage: a new rate starts on a date and never rewrites a day already earned.
/// It also ends on a date (owner, 7 Dec 2026): a rate with no end stood for every day after it, so a monthly salary set
/// afterwards was never paid on any screen. Ending it is additive - every row written before this has no end date, which
/// keeps meaning "still in force", so no day already earned and no closed period changes.
/// </summary>
public sealed class WorkerDayRate : BaseEntity
{
    public Guid WorkerId { get; private set; }
    public decimal DailyRate { get; private set; }
    public DateOnly EffectiveFrom { get; private set; }

    /// <summary>The last day this rate pays for, or null while it is still in force.</summary>
    public DateOnly? EndsOn { get; private set; }

    public Guid CreatedById { get; private set; }

    private WorkerDayRate()
    {
    }

    public static WorkerDayRate Set(Guid workerId, decimal dailyRate, DateOnly effectiveFrom, Guid createdById, DateOnly? endsOn = null)
    {
        if (workerId == Guid.Empty || createdById == Guid.Empty)
            throw new BusinessRuleValidationException("The worker and the acting user are required.");
        if (dailyRate <= 0 || decimal.Round(dailyRate, 2) != dailyRate)
            throw new BusinessRuleValidationException("The day rate must be more than zero with at most two decimal places.");
        if (endsOn is { } lastDay && lastDay < effectiveFrom)
            throw new BusinessRuleValidationException("The day rate cannot end before the day it starts.");
        return new WorkerDayRate { WorkerId = workerId, DailyRate = dailyRate, EffectiveFrom = effectiveFrom, EndsOn = endsOn, CreatedById = createdById };
    }

    /// <summary>
    /// Corrects a rate that was typed wrong (review P1-3: 700 instead of 70 stood for the whole day with no way back).
    /// The handler only calls this for a date that has not been settled yet; a day already paid keeps its rate.
    /// </summary>
    public decimal Correct(decimal dailyRate, Guid actorUserId)
    {
        if (actorUserId == Guid.Empty)
            throw new BusinessRuleValidationException("The acting user is required.");
        if (dailyRate <= 0 || decimal.Round(dailyRate, 2) != dailyRate)
            throw new BusinessRuleValidationException("The day rate must be more than zero with at most two decimal places.");
        var before = DailyRate;
        DailyRate = dailyRate;
        return before;
    }

    /// <summary>
    /// Ends the rate on a day: that day is still paid at this rate and the days after it are not. Returns the end date it
    /// had before, so the audit entry can say what changed. A day already settled keeps its rate: the caller refuses a date
    /// before today, and no row is ever rewritten or deleted.
    /// </summary>
    public DateOnly? End(DateOnly endsOn, Guid actorUserId)
    {
        if (actorUserId == Guid.Empty)
            throw new BusinessRuleValidationException("The acting user is required.");
        if (endsOn < EffectiveFrom)
            throw new BusinessRuleValidationException("The day rate cannot end before the day it starts.");
        var before = EndsOn;
        EndsOn = endsOn;
        return before;
    }

    /// <summary>Whether this rate pays for that day.</summary>
    public bool PaysFor(DateOnly day) => EffectiveFrom <= day && (EndsOn is null || day <= EndsOn);
}
