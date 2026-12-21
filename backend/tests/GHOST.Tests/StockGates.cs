using GHOST.Application.Inventory;
using GHOST.Infrastructure.Persistence;
using GHOST.Infrastructure.Persistence.Repositories;

namespace GHOST.Tests;

/// <summary>
/// The stocktake gate for tests. <see cref="Open"/> is for the paths whose subject is not the count: it grants at once.
/// <see cref="Guarded"/> is the real gate, so a test that opens a count exercises the refusal the venue sees.
/// </summary>
internal static class StockGates
{
    public static IStockWriteGate Open { get; } = new AlwaysOpen();

    public static IStockWriteGate Guarded(GHOSTDbContext db) => new StockWriteGate(db, new StocktakeOpenGuard(db));

    private sealed class AlwaysOpen : IStockWriteGate
    {
        public Task<StockGateResult> EnterAsync(StockWriteKind kind, CancellationToken cancellationToken = default)
            => Task.FromResult(StockGateResult.Ok);
    }
}
