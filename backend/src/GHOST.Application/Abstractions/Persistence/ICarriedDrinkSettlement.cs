namespace GHOST.Application.Abstractions.Persistence;

/// <summary>One cancelled session's waiting drinks that nobody charged, turned into what the session owner owes.</summary>
public sealed record WaitingDrinkDebt(Guid SessionId, Guid OwnerUserId, decimal Amount, string Summary);

/// <summary>
/// When a shift closes, the drinks a cancelled session of that shift still carries (never charged on the till) become a debt on the
/// session owner. A drink is chargeable OR a debt, never both: the items are taken off the carried list in the same save.
/// </summary>
public interface ICarriedDrinkSettlement
{
    /// <summary>Marks the waiting, priced drinks as taken (tracked, saved by the caller's unit of work) and returns one debt per session.</summary>
    Task<IReadOnlyList<WaitingDrinkDebt>> TakeWaitingDrinksAsync(Guid shiftId, Guid actorUserId, CancellationToken cancellationToken = default);
}
