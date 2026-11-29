namespace GHOST.Application.Reads;

/// <summary>One stretch of play on one device, as billed. Display only: the amount on the invoice is the sale's own gaming line.</summary>
public sealed record GamingSegmentDto(
    string DeviceName, string PlayType, decimal HourlyRate,
    DateTimeOffset StartedAt, DateTimeOffset? EndedAt, long BillableSeconds);

public sealed record SaleGamingDetailDto(
    Guid SessionId, DateTimeOffset StartedAt, DateTimeOffset? EndedAt, long BillableSeconds,
    IReadOnlyList<GamingSegmentDto> Segments);

public interface ISaleGamingQueries
{
    /// <summary>The play time behind an invoice's gaming line, or null when the invoice has no session.</summary>
    Task<SaleGamingDetailDto?> GetAsync(Guid saleId, CancellationToken ct);
}
