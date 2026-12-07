using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;

namespace GHOST.LoadTests;

/// <summary>
/// The run refuses to start unless it is pointed at a throwaway database on loopback, the same rule the CI seed tool
/// applies. A load test writes invoices, shifts and stock movements; it must never be one typo away from the venue's
/// real database (GHOST or GHOST2).
/// </summary>
public static class TargetGuard
{
    private static readonly Regex ThrowawayName = new(@"^GHOST_E2E_[0-9]+(_[0-9]+)?$", RegexOptions.CultureInvariant);

    public static async Task<string> VerifyAsync(LoadSettings settings, CancellationToken cancellationToken = default)
    {
        var builder = new SqlConnectionStringBuilder(settings.ConnectionString);
        var server = builder.DataSource.Replace("tcp:", string.Empty, StringComparison.OrdinalIgnoreCase).Trim();

        var onLoopback = server.StartsWith("127.0.0.1", StringComparison.Ordinal)
                         || server.StartsWith("localhost", StringComparison.OrdinalIgnoreCase)
                         || server.StartsWith("(local)", StringComparison.OrdinalIgnoreCase);
        if (!onLoopback)
            throw new InvalidOperationException($"the database server '{builder.DataSource}' is not loopback. This test only runs on a local throwaway server.");

        if (!ThrowawayName.IsMatch(builder.InitialCatalog))
            throw new InvalidOperationException($"the database '{builder.InitialCatalog}' is not a throwaway GHOST_E2E_<run id> database.");

        if (!string.Equals(settings.ConfirmDatabase, builder.InitialCatalog, StringComparison.Ordinal))
            throw new InvalidOperationException($"GHOST_LOAD_CONFIRM_DATABASE must repeat the database name '{builder.InitialCatalog}' exactly.");

        var api = new Uri(settings.ApiBaseUrl);
        if (!api.IsLoopback)
            throw new InvalidOperationException($"the API '{settings.ApiBaseUrl}' is not loopback. This test only runs against a local API.");

        await using var connection = new SqlConnection(settings.ConnectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new SqlCommand("SELECT DB_NAME(), CAST(SERVERPROPERTY('Edition') AS nvarchar(128))", connection);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
            throw new InvalidOperationException("the database did not answer the identity check.");

        var liveName = reader.GetString(0);
        var edition = reader.IsDBNull(1) ? "unknown" : reader.GetString(1);
        if (!string.Equals(liveName, builder.InitialCatalog, StringComparison.Ordinal))
            throw new InvalidOperationException($"the connection reports database '{liveName}', not '{builder.InitialCatalog}'.");

        Console.WriteLine($"  database: {liveName} ({edition})");
        return liveName;
    }
}
