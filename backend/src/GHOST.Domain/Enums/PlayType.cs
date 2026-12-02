namespace GHOST.Domain.Enums;

public enum PlayType
{
    Single = 1,
    Multi = 2,

    /// <summary>Watching a film in a room instead of playing. Billed at its own hourly rate; a device supports it only when it has this rate.</summary>
    Movie = 3
}