using GHOST.Domain.Enums;

namespace GHOST.Application.Expenses;

/// <summary>
/// Where an expense may be paid from (owner, 16 Dec 2026, the final financial rules he set for the tests and forbade
/// changing to make a test pass): an ordinary expense leaves the open shift's drawer, and never more cash than the drawer
/// holds. The one personal path is the admin paying from his own pocket: a venue expense and a payable owed to him, with
/// no cash movement. The treasury is not a source for an expense - the product used to offer it, and he recorded that as
/// a Known Product Gap that blocks final financial acceptance.
/// </summary>
public static class ExpenseSourcePolicy
{
    /// <summary>The code the screen acts on, the way the salary over-payment refusal carries one.</summary>
    public const string TreasuryRefusedCode = "ExpenseSourceTreasury";

    public const string TreasuryRefused =
        "An expense is not paid from the treasury. It leaves the open shift's drawer, or the admin pays it from his own pocket and the venue owes it back to him.";

    /// <summary>True for the two sources an expense may be recorded from; the treasury is refused, and so is anything new.</summary>
    public static bool IsAllowed(MoneySource source) => source is MoneySource.Drawer or MoneySource.Outside;
}
