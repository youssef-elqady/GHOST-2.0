namespace GHOST.Application.Abstractions.Persistence;

/// <summary>
/// While a stocktake is open (counting, not yet submitted) no stock may move, so the count and the system quantity stay comparable.
/// Read-only check used by every handler that changes stock.
/// </summary>
public interface IStocktakeOpenGuard
{
    Task<bool> IsAnyOpenAsync(CancellationToken cancellationToken = default);

    /// <summary>The message shown to staff, in Arabic.</summary>
    public const string Message = "الجرد شغال دلوقتي، مينفعش أي حركة مخزون (بيع أو استلام أو تعديل) لحد ما الجرد يتقفل. خلّصوا الجرد أو الغوا العدّ الأول وبعدين كملوا.";
}
