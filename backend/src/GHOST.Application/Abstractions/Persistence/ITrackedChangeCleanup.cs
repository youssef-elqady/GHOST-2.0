namespace GHOST.Application.Abstractions.Persistence;

/// <summary>
/// A unit of work that can throw away the rows it added and has not saved. A failed save leaves the entities it tried to
/// write tracked as Added, so a later save in the same unit of work would write them after all; a handler that tells the
/// person "nothing was written" calls this so the statement stays true. Optional on purpose: only the real unit of work
/// can do it, and a fake that cannot is not made to pretend.
/// </summary>
public interface ITrackedChangeCleanup
{
    void DiscardAddedChanges();
}
