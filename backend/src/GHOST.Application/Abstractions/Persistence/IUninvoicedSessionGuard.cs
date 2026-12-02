namespace GHOST.Application.Abstractions.Persistence;

/// <summary>Read-only check used when a shift closes. Same meaning as the CompletedSessionNotInvoiced alert.</summary>
public interface IUninvoicedSessionGuard
{
    /// <summary>Sessions completed in this shift (not voided) that have no Paid or Refunded invoice.</summary>
    Task<int> CountCompletedWithoutInvoiceAsync(Guid shiftId, CancellationToken cancellationToken = default);
}
