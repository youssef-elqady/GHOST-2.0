using GHOST.Domain.Entities;

namespace GHOST.Application.Cash;

/// <summary>
/// One treasury cash-in with what was already taken out of it. A collection of a debt adds to the pool; a refund paid
/// back with no shift open takes from it, and is never drawn again, so its signed remainder is its full negative amount.
/// </summary>
public sealed record TreasuryCashInBalance(Guid Id, TreasuryCashPurpose Purpose, decimal Amount, decimal Drawn, DateTimeOffset CreatedAt)
{
    public decimal Remaining => Amount - Drawn;

    public decimal SignedRemaining => Purpose == TreasuryCashPurpose.Refund ? -Amount : Remaining;
}

/// <summary>One piece of money leaving the treasury: a shift's cash, or a treasury cash-in.</summary>
public sealed record TreasuryAllocation(Guid? ShiftId, Guid? CashInId, bool ShiftWasOpen, decimal Amount);

/// <summary>
/// Where the venue's cash is, in one place: the open drawer, a closed shift's counted cash that was not collected yet,
/// and the money that came into the treasury outside a drawer. Before 11 Dec 2026 the pool was only drawer cash, so a
/// debt the Admin collected had nowhere to live; now it is part of the same pool and every reader gets one number.
/// </summary>
public static class TreasuryPoolCalculator
{
    public static TreasuryPool Compute(
        IReadOnlyList<Shift> openShifts,
        ClosedShiftCashSnapshot? latestClosed,
        IReadOnlyList<TreasuryCashInBalance> cashIns)
    {
        var openShift = openShifts.Count == 1 ? openShifts[0] : null;
        var openDrawer = openShift?.ExpectedCash ?? 0m;

        var uncollected = new List<UncollectedClosedShift>();
        var closedLeft = 0m;
        if (openShift is null && latestClosed is not null)
        {
            var left = Math.Max(0m, latestClosed.ActualCash - latestClosed.AlreadyCollected);
            closedLeft = left;
            uncollected.Add(new UncollectedClosedShift(latestClosed.ShiftId, latestClosed.ActualCash, latestClosed.AlreadyCollected, left));
        }

        var cashInTotal = cashIns.Sum(cashIn => cashIn.SignedRemaining);
        var total = openDrawer + closedLeft + cashInTotal;

        return new TreasuryPool(
            total < 0m ? 0m : total,
            openShift?.Id,
            openDrawer,
            uncollected,
            cashIns);
    }

    /// <summary>
    /// Splits an amount leaving the treasury across what really holds it: the open drawer first, then a closed shift's
    /// counted cash, then the money that came in outside a drawer, oldest first. An empty or short result means the pool
    /// cannot cover the amount and the caller must refuse before anything is written.
    /// </summary>
    public static IReadOnlyList<TreasuryAllocation> Allocate(TreasuryPool pool, decimal amount)
    {
        var left = amount;
        var parts = new List<TreasuryAllocation>();
        if (left <= 0m)
            return parts;

        if (pool.OpenShiftId is { } openShiftId && pool.OpenDrawerCash > 0m)
        {
            var take = Math.Min(left, pool.OpenDrawerCash);
            parts.Add(new TreasuryAllocation(openShiftId, null, true, take));
            left -= take;
        }

        foreach (var closed in pool.UncollectedClosedShifts)
        {
            if (left <= 0m) break;
            var take = Math.Min(left, closed.Uncollected);
            if (take <= 0m) continue;
            parts.Add(new TreasuryAllocation(closed.ShiftId, null, false, take));
            left -= take;
        }

        foreach (var cashIn in pool.UnspentCashIns.OrderBy(c => c.CreatedAt).ThenBy(c => c.Id))
        {
            if (left <= 0m) break;
            if (cashIn.Purpose == TreasuryCashPurpose.Refund) continue;
            if (cashIn.Remaining <= 0m) continue;
            var take = Math.Min(left, cashIn.Remaining);
            parts.Add(new TreasuryAllocation(null, cashIn.Id, false, take));
            left -= take;
        }

        return parts;
    }
}
