using Microsoft.AspNetCore.Mvc;

namespace GHOST.API.Contracts;

/// <summary>
/// A member of the JSON body that the endpoint cannot work without, and the answer a request that left it out gets.
/// The message names the field exactly as the client sends it - camelCase, with its index for a line in a list - because
/// the mistake this closes is a body that bound silently to 0 or false: a missing amount recorded a zero pound payment,
/// a missing movement type moved stock, a missing track flag switched stock counting off, a missing shift id turned a
/// contract mistake into a 403.
/// Only presence is decided here. A value that is present but wrong is still the handler's or the domain's to refuse, so
/// zero stays legitimate wherever zero is a real answer (the opening cash of an empty drawer, a stocktake line counted
/// as none, the minimum-stock threshold, a discount that is not there) and is refused where it is not (a payment, a sale
/// price, a quantity).
/// </summary>
public static class RequestField
{
    /// <summary>The 400 for a body that left <paramref name="field"/> out.</summary>
    public static IActionResult Missing(string field)
        => new BadRequestObjectResult(new { error = $"{field} is required." });
}
