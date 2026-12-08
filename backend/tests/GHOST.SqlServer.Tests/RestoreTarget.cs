using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;

namespace GHOST.SqlServer.Tests;

/// <summary>
/// The one place in this suite that creates and drops a database, and only ever one it named itself: a restore target
/// derived from the scratch database's own name. Nothing else is touched, no RESTORE ever uses REPLACE, and the name is
/// checked before the first connection is opened, so a typo can never drop a real database.
/// </summary>
internal static partial class RestoreTarget
{
    internal const string Marker = "_restore_";

    [GeneratedRegex("^GHOST_(SCRATCH|IT)_[A-Za-z0-9_]{1,40}$")]
    private static partial Regex AllowedCatalog();

    /// <summary>A new restore-target name for <paramref name="source"/>, or an exception when it cannot be safe.</summary>
    internal static string NameFor(string source)
    {
        if (!AllowedCatalog().IsMatch(source))
            throw new InvalidOperationException("Restore tests only run from a GHOST_SCRATCH_*/GHOST_IT_* database.");

        var prefixLength = source.StartsWith("GHOST_SCRATCH_", StringComparison.Ordinal) ? "GHOST_SCRATCH_".Length : "GHOST_IT_".Length;
        var prefix = source[..prefixLength];
        var tail = source[prefixLength..];
        var suffix = Marker + DateTime.UtcNow.ToString("MMdd_HHmmss", CultureInfo.InvariantCulture) + "_" +
                     Guid.NewGuid().ToString("N")[..4];

        // The guard regex allows 40 characters after the prefix.
        var room = 40 - suffix.Length;
        if (tail.Length > room) tail = tail[..room];

        var name = prefix + tail + suffix;
        AssertIsRestoreTarget(name, source);
        return name;
    }

    /// <summary>The same server and credentials as the scratch database, pointed at the restored copy.</summary>
    internal static string ConnectionStringFor(string target, string sourceConnectionString)
    {
        var builder = new SqlConnectionStringBuilder(sourceConnectionString)
        {
            InitialCatalog = target,
            // A pooled connection would keep the restored database busy when it is dropped at the end of the test.
            Pooling = false
        };
        return builder.ConnectionString;
    }

    internal static void AssertIsRestoreTarget(string name, string source)
    {
        if (string.IsNullOrWhiteSpace(name) || !AllowedCatalog().IsMatch(name))
            throw new InvalidOperationException($"'{name}' is not a database this suite may create.");
        if (!name.Contains(Marker, StringComparison.Ordinal))
            throw new InvalidOperationException($"'{name}' is not a restore target: it must contain '{Marker}'.");
        if (string.Equals(name, source, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The restore target cannot be the scratch database itself.");
    }
}
