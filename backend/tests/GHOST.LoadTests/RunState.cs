using System.Collections.Concurrent;

namespace GHOST.LoadTests;

/// <summary>
/// What the load phase actually did, counted outside NBomber so the report can compare the API's own records with an
/// independently kept tally (invoices created, revenue the oracle expects, refusals by reason).
/// </summary>
public sealed class RunState
{
    private long _attempts;
    private long _created;
    private long _refused;
    private long _transportErrors;
    private long _serverErrors;

    public DateTimeOffset StartedAt { get; } = DateTimeOffset.UtcNow;
    public ConcurrentDictionary<Guid, decimal> SoldQuantity { get; } = new();
    public ConcurrentDictionary<string, int> Refusals { get; } = new();

    public long Attempts => Interlocked.Read(ref _attempts);
    public long Created => Interlocked.Read(ref _created);
    public long Refused => Interlocked.Read(ref _refused);
    public long TransportErrors => Interlocked.Read(ref _transportErrors);
    public long ServerErrors => Interlocked.Read(ref _serverErrors);

    public void Attempt() => Interlocked.Increment(ref _attempts);

    public void RecordCreated(ProductRow product, decimal quantity, decimal unitPrice)
    {
        Interlocked.Increment(ref _created);
        SoldQuantity.AddOrUpdate(product.Id, quantity, (_, existing) => existing + quantity);
        ExpectedRevenue += Oracle.LineTotal(unitPrice, quantity);
    }

    public decimal ExpectedRevenue { get; private set; }

    public void RecordRefused(string? error)
    {
        Interlocked.Increment(ref _refused);
        var key = Shorten(error);
        Refusals.AddOrUpdate(key, 1, (_, count) => count + 1);
    }

    public void RecordTransportError() => Interlocked.Increment(ref _transportErrors);

    public void RecordServerError() => Interlocked.Increment(ref _serverErrors);

    private static string Shorten(string? error)
    {
        if (string.IsNullOrWhiteSpace(error)) return "(no message)";
        var text = error.Length > 120 ? error[..120] : error;
        return text.Replace('\r', ' ').Replace('\n', ' ');
    }
}
