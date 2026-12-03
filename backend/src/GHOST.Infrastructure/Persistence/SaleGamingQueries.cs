using GHOST.Application.Reads;
using Microsoft.EntityFrameworkCore;

namespace GHOST.Infrastructure.Persistence;

/// <summary>Read-only. Durations come from the domain's own billable-time method; nothing is priced here.</summary>
public sealed class SaleGamingQueries : ISaleGamingQueries
{
    private readonly GHOSTDbContext _db;
    public SaleGamingQueries(GHOSTDbContext db) => _db = db;

    public async Task<SaleGamingDetailDto?> GetAsync(Guid saleId, CancellationToken ct)
    {
        var sessionId = await _db.Sales.AsNoTracking().Where(s => s.Id == saleId).Select(s => s.SessionId).FirstOrDefaultAsync(ct);
        if (sessionId is null) return null;
        var session = await _db.Sessions.AsNoTracking()
            .Include(x => x.Segments).ThenInclude(g => g.Pauses)
            .AsSplitQuery()
            .FirstOrDefaultAsync(x => x.Id == sessionId, ct);
        if (session is null) return null;
        var ids = session.Segments.Select(g => g.DeviceId).Distinct().ToList();
        var names = await _db.Devices.AsNoTracking().Where(d => ids.Contains(d.Id)).ToDictionaryAsync(d => d.Id, d => d.Name, ct);
        var segments = session.Segments.OrderBy(g => g.StartedAt).Select(g => new GamingSegmentDto(
            names.GetValueOrDefault(g.DeviceId, ""), g.PlayType.ToString(), g.AppliedHourlyRate,
            g.StartedAt, g.EndedAt, BillableSeconds(g))).ToList();
        var started = segments.Count > 0 ? segments[0].StartedAt : session.CreatedAt;
        var ended = segments.Count > 0 && segments.All(g => g.EndedAt.HasValue) ? segments.Max(g => g.EndedAt) : null;
        return new SaleGamingDetailDto(session.Id, started, ended, segments.Sum(g => g.BillableSeconds), segments);
    }

    /// <summary>
    /// The seconds a played segment really took. The domain figure is used when it is positive; otherwise the segment's
    /// own start and end are used, so a receipt can never print a zero duration for time that was actually played and
    /// charged (owner's receipt, 21:58: one minute played, 2.00 EGP charged, duration shown as 00:00).
    /// </summary>
    private static long BillableSeconds(GHOST.Domain.Entities.SessionSegment segment)
    {
        var billed = (long)segment.GetBillableDuration().TotalSeconds;
        if (billed > 0 || segment.EndedAt is null) return billed;
        return Math.Max(0, (long)(segment.EndedAt.Value - segment.StartedAt).TotalSeconds);
    }
}
