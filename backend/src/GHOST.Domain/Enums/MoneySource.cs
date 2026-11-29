namespace GHOST.Domain.Enums;

/// <summary>Where money for a payment or expense actually came from.</summary>
public enum MoneySource
{
    /// <summary>Paid out of the open shift's drawer: it moves the cash ledger and the shift close difference.</summary>
    Drawer = 1,

    /// <summary>Paid from the shop's money outside the drawer (bank, owner's pocket): an expense for the month, no drawer movement.</summary>
    Outside = 2
}
