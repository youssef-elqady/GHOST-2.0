using GHOST.Application.Abstractions.Persistence;
using GHOST.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace GHOST.Infrastructure.Persistence.Repositories;

public sealed class StocktakeOpenGuard : IStocktakeOpenGuard
{
    private readonly GHOSTDbContext _db;

    public StocktakeOpenGuard(GHOSTDbContext db) => _db = db;

    public Task<bool> IsAnyOpenAsync(CancellationToken cancellationToken = default) =>
        _db.Stocktakes.AsNoTracking().AnyAsync(s => s.Status == StocktakeStatus.Open, cancellationToken);
}
