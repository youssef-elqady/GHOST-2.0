namespace GHOST.Oracle;

/// <summary>
/// A tiny fixed-seed generator so a sweep of hundreds of cases is reproducible: the same seed always produces the same
/// cases, on every machine and every run. No package, no dependency on the runtime's Random implementation.
/// </summary>
public sealed class DeterministicRandom
{
    private ulong _state;

    public DeterministicRandom(ulong seed) => _state = seed == 0UL ? 0x9E3779B97F4A7C15UL : seed;

    public ulong NextULong()
    {
        _state ^= _state << 13;
        _state ^= _state >> 7;
        _state ^= _state << 17;
        return _state;
    }

    /// <summary>A number in [minInclusive, maxExclusive).</summary>
    public int Next(int minInclusive, int maxExclusive)
        => minInclusive + (int)(NextULong() % (ulong)(maxExclusive - minInclusive));

    public decimal NextDecimal(int minInclusive, int maxExclusive, int decimals)
    {
        var scale = (decimal)Math.Pow(10, decimals);
        var value = Next(minInclusive * (int)scale, maxExclusive * (int)scale);
        return value / scale;
    }

    public bool NextBool() => (NextULong() & 1UL) == 1UL;

    public T Pick<T>(IReadOnlyList<T> items) => items[Next(0, items.Count)];
}
