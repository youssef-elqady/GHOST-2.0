namespace GHOST.Application.Common.Exceptions;

/// <summary>
/// The database chose this operation as a deadlock victim (SQL error 1205, or application lock result -3).
/// Everything the attempt did was rolled back, so the WHOLE operation may be run again on a new DbContext.
/// </summary>
public sealed class RetryableDeadlockException : Exception
{
    public RetryableDeadlockException(string message, Exception? innerException = null) : base(message, innerException) { }
}
