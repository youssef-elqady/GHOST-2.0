using System.Text.RegularExpressions;
using GHOST.Domain.Common;
using Microsoft.Data.SqlClient;

namespace GHOST.API.Security;

/// <summary>
/// TEST-ONLY clock control. The endpoint exists only when ALL of these hold: GHOST_TEST_CLOCK=1 in the environment,
/// the database is named GHOST_E2E_&lt;digits&gt;, and the SQL Server is on this machine. A normal installation never
/// sets the variable and never has such a database name, so the endpoint is not mapped (404) and the clock is the real one.
/// </summary>
public static class TestClockGate
{
    private static readonly Regex DbName = new(@"^GHOST_E2E_[0-9]+(_[0-9]+)?$", RegexOptions.Compiled);

    public static bool IsAllowed(string? connectionString)
    {
        if (Environment.GetEnvironmentVariable("GHOST_TEST_CLOCK") != "1" || string.IsNullOrWhiteSpace(connectionString))
            return false;
        try
        {
            var b = new SqlConnectionStringBuilder(connectionString);
            var server = b.DataSource.Replace("tcp:", "", StringComparison.OrdinalIgnoreCase);
            var loopback = server.StartsWith("127.0.0.1", StringComparison.Ordinal) || server.StartsWith("localhost", StringComparison.OrdinalIgnoreCase);
            return loopback && DbName.IsMatch(b.InitialCatalog);
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    public sealed record SetClockRequest(DateTimeOffset? UtcNow, double? OffsetDays);

    public static void Map(WebApplication app)
    {
        app.Logger.LogWarning("TEST CLOCK ENDPOINT IS ENABLED (throwaway test database only). This must never appear on a real installation.");
        app.MapPost("/api/test/clock", (SetClockRequest request) =>
        {
            var offset = request.UtcNow is { } target ? target - DateTimeOffset.UtcNow : TimeSpan.FromDays(request.OffsetDays ?? 0);
            GhostClock.SetOffset(offset);
            return Results.Ok(new { utcNow = GhostClock.UtcNow, offsetDays = GhostClock.Offset.TotalDays });
        }).RequireAuthorization(AuthorizationPolicies.AdminOnly);
    }
}
