namespace GHOST.Oracle;

/// <summary>
/// The time windows and limits the owner set, in one place: the 5-minute free cancel, the 5-minute product refund,
/// the 5-720 minute time limit, and the 1440-minute ceiling when more time is added.
/// </summary>
public static class PolicyRules
{
    public static readonly TimeSpan FreeCancelWindow = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan RefundWindow = TimeSpan.FromMinutes(5);

    public const int MinTimeLimitMinutes = 5;
    public const int MaxTimeLimitMinutes = 720;
    public const int MaxTotalTimeLimitMinutes = 1440;

    /// <summary>Inside the window (boundary included) a session is cancelled with no charge and no debt on the staff member.</summary>
    public static bool FreeCancel(TimeSpan sinceStart, TimeSpan window) => sinceStart <= window;

    /// <summary>A staff refund is allowed only on the person's own invoice, in their own open shift, for products, inside the window.</summary>
    public static bool StaffRefundAllowed(
        bool sameStaffMember, bool sameOpenShift, bool productsOnly, TimeSpan sinceSale, TimeSpan window)
        => sameStaffMember && sameOpenShift && productsOnly && sinceSale <= window;

    public static bool TimeLimitValid(int? minutes) => minutes is null || minutes is >= MinTimeLimitMinutes and <= MaxTimeLimitMinutes;

    public static bool ExtensionValid(int currentLimit, int extraMinutes)
        => extraMinutes is >= MinTimeLimitMinutes and <= MaxTimeLimitMinutes
           && currentLimit + extraMinutes <= MaxTotalTimeLimitMinutes;
}
