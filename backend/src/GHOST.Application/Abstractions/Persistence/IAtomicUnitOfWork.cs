namespace GHOST.Application.Abstractions.Persistence;

/// <summary>
/// One database transaction around several saves, so a money change that touches more than one row commits or none of it
/// does (review P1-4: a person payment split over two sources left the first slice committed when the second failed).
/// The work decides: returning Commit = false rolls everything back.
/// </summary>
public interface IAtomicUnitOfWork
{
    Task<(bool Commit, T Value)> InTransactionAsync<T>(
        Func<CancellationToken, Task<(bool Commit, T Value)>> work,
        CancellationToken cancellationToken = default);
}
