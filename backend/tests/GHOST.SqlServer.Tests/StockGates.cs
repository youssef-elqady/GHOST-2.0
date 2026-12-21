using GHOST.Application.Inventory;
using GHOST.Infrastructure.Persistence;
using GHOST.Infrastructure.Persistence.Repositories;

namespace GHOST.SqlServer.Tests;

/// <summary>
/// The real stocktake gate on the scratch database, so these tests exercise the shared/exclusive application lock and not
/// only the open-count check.
/// </summary>
internal static class StockGates
{
    public static IStockWriteGate For(GHOSTDbContext db) => new StockWriteGate(db, new StocktakeOpenGuard(db));
}
