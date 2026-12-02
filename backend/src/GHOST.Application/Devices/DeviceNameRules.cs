using GHOST.Domain.Common;

namespace GHOST.Application.Devices;

/// <summary>Device names must stay distinguishable for the counter staff: compared after the shared fold rule.</summary>
public static class DeviceNameRules
{
    public static bool IsTaken(
        string candidate,
        IEnumerable<(Guid Id, string Name)> existing,
        Guid? exceptId = null)
    {
        var folded = NameNormalizer.Fold(candidate);
        return existing.Any(device =>
            device.Id != exceptId && NameNormalizer.Fold(device.Name) == folded);
    }
}
