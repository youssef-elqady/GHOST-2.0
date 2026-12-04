namespace GHOST.Application.Debts;

/// <summary>One place a person owes from: an invoice, or a debt the admin wrote by hand.</summary>
public sealed record DebtSourceRow(
    /// <summary>"Invoice" or "Manual".</summary>
    string Kind,
    Guid Id,
    /// <summary>The invoice number for an invoice, or the reason the admin typed for a manual debt.</summary>
    string Label,
    DateTimeOffset At,
    decimal Amount,
    decimal Paid,
    decimal Remaining);

/// <summary>
/// One person and everything they owe, whatever the source (owner, 3 Dec 23:36: رضا owed 25 from a shift and 100 the
/// admin added by hand, and he wants one person with 125 and the breakdown under it). Nothing is merged or deleted: the
/// total is computed over the sources, and each source keeps its own payments.
/// </summary>
public sealed record PersonDebtRow(
    /// <summary>customer:&lt;id&gt;, worker:&lt;id&gt; or name:&lt;folded name&gt;. Stable across a refresh.</summary>
    string Key,
    string Name,
    decimal Total,
    decimal Paid,
    decimal Remaining,
    IReadOnlyList<DebtSourceRow> Sources);

public interface IPeopleDebtQueries
{
    /// <summary>Every person with something open, largest remaining first.</summary>
    Task<IReadOnlyList<PersonDebtRow>> ListAsync(string? search, CancellationToken cancellationToken = default);

    /// <summary>Whether a payment on any source already carries this idempotency key (invoice payment or manual settlement).</summary>
    Task<bool> HasPaymentWithKeyAsync(string key, CancellationToken cancellationToken = default);

    /// <summary>
    /// What a payment already recorded under this idempotency key moved, or null when the key was never used. A retry of a
    /// person payment answers with the original amount instead of a fresh zero (review P1-4, P2-5).
    /// </summary>
    Task<decimal?> PaidWithKeyAsync(string key, CancellationToken cancellationToken = default);
}
