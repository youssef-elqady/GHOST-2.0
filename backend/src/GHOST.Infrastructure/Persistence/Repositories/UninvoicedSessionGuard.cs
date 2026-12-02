using GHOST.Application.Abstractions.Persistence;
using GHOST.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace GHOST.Infrastructure.Persistence.Repositories;

public sealed class UninvoicedSessionGuard : IUninvoicedSessionGuard
{
    private readonly GHOSTDbContext _db;

    public UninvoicedSessionGuard(GHOSTDbContext db) => _db = db;

    // Same condition as alert 8 in AlertQueries (completed, not voided, no Paid or Refunded invoice), limited to the shift that ended it.
    public Task<int> CountCompletedWithoutInvoiceAsync(Guid shiftId, CancellationToken cancellationToken = default) =>
        _db.Sessions.AsNoTracking()
            .Where(s => s.EndShiftId == shiftId && s.Status == SessionStatus.Completed && !s.IsVoided
                        && !_db.Sales.Any(x => x.SessionId == s.Id
                                               && (x.Status == SaleStatus.Paid || x.Status == SaleStatus.Refunded)))
            .CountAsync(cancellationToken);
}
