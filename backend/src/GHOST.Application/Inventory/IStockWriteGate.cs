namespace GHOST.Application.Inventory;

/// <summary>Why a path is entering the gate. A count start is the one that closes it.</summary>
public enum StockWriteKind
{
    /// <summary>Anything that moves stock: sale, refund, receipt, correction, consumption, adjustment, approval.</summary>
    Movement,

    /// <summary>Starting a stocktake: the only writer allowed to close the gate.</summary>
    CountStart,
}

/// <summary>The outcome of entering the gate. A refusal carries the message the caller returns to the user.</summary>
public sealed record StockGateResult(bool Acquired, string? Error)
{
    public static readonly StockGateResult Ok = new(true, null);

    public static StockGateResult Refused(string error) => new(false, error);
}

public static class StockGateMessages
{
    /// <summary>What the till shows while it waits for the gate.</summary>
    public const string Waiting = "جاري التحقق من حالة المخزون...";

    /// <summary>
    /// Returned when the gate could not be taken in time. Nothing was written, so the cashier can simply retry; the sale
    /// is never completed with an unknown outcome.
    /// </summary>
    public const string Busy = "التحقق من حالة المخزون أخد وقت أطول من المتوقع، ومفيش حاجة اتسجلت. جرّب تاني بعد لحظة.";
}

/// <summary>
/// The one entry point every stock write goes through (owner, 21 Dec 2026). It does two things and nothing else:
/// it takes the stocktake gate lock, and then it checks whether a count is open.
///
/// The lock is what makes it atomic. Checking the open count inside a transaction is not enough on its own: two
/// transactions can both read "no count open" under READ COMMITTED before either commits, and the unique index on the
/// stocktake status only stops a second count, never a count and a sale. A shared holder (a movement) runs beside other
/// movements; the exclusive holder (a count start) waits for them and keeps new ones out until it commits.
/// </summary>
public interface IStockWriteGate
{
    /// <summary>
    /// Enter the gate. The caller must already have an open write transaction: the lock is owned by that transaction and
    /// released by its commit or rollback, so a refusal writes nothing and a crash cannot leave it held.
    /// </summary>
    Task<StockGateResult> EnterAsync(StockWriteKind kind, CancellationToken cancellationToken = default);
}
