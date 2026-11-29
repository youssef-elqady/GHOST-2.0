using GHOST.API.Security;
using GHOST.Domain.Common;

namespace GHOST.Tests;

// The clock is process-wide: this collection runs alone so no other test sees a moved clock.
[CollectionDefinition("clock", DisableParallelization = true)]
public sealed class ClockCollection;

[Collection("clock")]
public sealed class TestClockTests : IDisposable
{
    public TestClockTests() => GhostClock.SetOffset(TimeSpan.Zero);
    public void Dispose()
    {
        GhostClock.SetOffset(TimeSpan.Zero);
        Environment.SetEnvironmentVariable("GHOST_TEST_CLOCK", null);
    }

    [Fact]
    public void Default_clock_is_the_real_clock()
    {
        var before = DateTimeOffset.UtcNow;
        var now = GhostClock.UtcNow;
        var after = DateTimeOffset.UtcNow;
        Assert.InRange(now, before, after);
        Assert.Equal(TimeSpan.Zero, GhostClock.Offset);
    }

    [Fact]
    public void Offset_moves_the_clock_and_zero_restores_it()
    {
        GhostClock.SetOffset(TimeSpan.FromDays(-90));
        Assert.InRange((DateTimeOffset.UtcNow - GhostClock.UtcNow).TotalDays, 89.99, 90.01);
        GhostClock.SetOffset(TimeSpan.Zero);
        Assert.InRange((DateTimeOffset.UtcNow - GhostClock.UtcNow).TotalSeconds, -1, 1);
    }

    [Fact]
    public void Time_provider_follows_the_ghost_clock()
    {
        GhostClock.SetOffset(TimeSpan.FromDays(-3));
        Assert.InRange((DateTimeOffset.UtcNow - new GHOST.API.GhostTimeProvider().GetUtcNow()).TotalDays, 2.99, 3.01);
    }

    [Theory]
    [InlineData("1", "Server=127.0.0.1,1433;Database=GHOST_E2E_123;User ID=sa;Password=x", true)]
    [InlineData("1", "Server=localhost;Database=GHOST_E2E_123;User ID=sa;Password=x", true)]
    [InlineData(null, "Server=127.0.0.1,1433;Database=GHOST_E2E_123;User ID=sa;Password=x", false)]
    [InlineData("0", "Server=127.0.0.1,1433;Database=GHOST_E2E_123;User ID=sa;Password=x", false)]
    [InlineData("1", "Server=127.0.0.1,1433;Database=GHOST2;User ID=sa;Password=x", false)]
    [InlineData("1", "Server=127.0.0.1,1433;Database=GHOST_RUNTIME_LOCAL;User ID=sa;Password=x", false)]
    [InlineData("1", "Server=prod-sql.example,1433;Database=GHOST_E2E_123;User ID=sa;Password=x", false)]
    [InlineData("1", "", false)]
    [InlineData("1", null, false)]
    public void Test_clock_endpoint_is_allowed_only_for_a_loopback_throwaway_database(string? env, string? cs, bool expected)
    {
        Environment.SetEnvironmentVariable("GHOST_TEST_CLOCK", env);
        Assert.Equal(expected, TestClockGate.IsAllowed(cs));
    }
}
