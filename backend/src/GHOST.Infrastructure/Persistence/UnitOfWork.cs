using GHOST.Application.Abstractions.Persistence;
using GHOST.Application.Common.Exceptions;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace GHOST.Infrastructure.Persistence;

public sealed class UnitOfWork : IUnitOfWork, IAtomicUnitOfWork, ITrackedChangeCleanup
{
    private readonly GHOSTDbContext _dbContext;

    public UnitOfWork(GHOSTDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public async Task<int> SaveChangesAsync(
        CancellationToken cancellationToken = default)
    {
        try
        {
            return await _dbContext.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException exception)
        {
            throw new PersistenceConflictException(
                "The data changed during this operation. Reload it and try again.",
                exception);
        }
        catch (DbUpdateException exception) when (IsUniqueConstraintViolation(exception))
        {
            throw new PersistenceConflictException(
                "This operation conflicts with an existing record. Refresh the data and try again.",
                exception);
        }
    }

    /// <summary>
    /// Detaches every entity this unit of work added and has not saved. Called after a save failed, so the rows that
    /// never reached the database cannot be written by a later save in the same scope.
    /// </summary>
    public void DiscardAddedChanges()
    {
        foreach (var entry in _dbContext.ChangeTracker.Entries().Where(e => e.State == EntityState.Added).ToList())
            entry.State = EntityState.Detached;
    }

    /// <summary>
    /// Runs the work inside one transaction when the provider is a real database, and commits only when the work says so.
    /// The in-memory provider has no transactions, so it runs the work as it is; every test that needs the rollback proof
    /// runs on SQL Server.
    /// </summary>
    public async Task<(bool Commit, T Value)> InTransactionAsync<T>(
        Func<CancellationToken, Task<(bool Commit, T Value)>> work,
        CancellationToken cancellationToken = default)
    {
        if (!_dbContext.Database.IsRelational())
            return await work(cancellationToken);

        await using var transaction = await _dbContext.Database.BeginTransactionAsync(cancellationToken);
        var (commit, value) = await work(cancellationToken);
        if (commit)
            await transaction.CommitAsync(cancellationToken);
        else
            await transaction.RollbackAsync(cancellationToken);
        return (commit, value);
    }

    private static bool IsUniqueConstraintViolation(Exception exception)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            if (current is SqlException sqlException &&
                (sqlException.Number == 2601 || sqlException.Number == 2627))
            {
                return true;
            }
        }

        return false;
    }
}
