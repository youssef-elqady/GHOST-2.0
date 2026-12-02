using System.Reflection;
using GHOST.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;

namespace GHOST.Tests.Migrations;

/// <summary>
/// Upgrade rule: an upgrade must never lose the venue's data. A migration may only ADD (tables, columns, indexes) or fill in
/// new things. Anything that removes or empties data (drop table/column, delete data, truncate, raw DROP/DELETE/TRUNCATE SQL)
/// fails this test unless the migration id is listed in <see cref="Reviewed"/> with the reason, after the owner approved it.
/// Level: a static scan of the migration operations. It does not run SQL.
/// </summary>
public sealed class MigrationsAreAdditiveTests
{
    /// <summary>Migrations that were reviewed and approved to remove or empty something. Empty means none has needed it.</summary>
    private static readonly Dictionary<string, string> Reviewed = new()
    {
    };

    private static IEnumerable<(string Id, Migration Migration)> All()
    {
        foreach (var type in typeof(GHOSTDbContext).Assembly.GetTypes().Where(t => typeof(Migration).IsAssignableFrom(t) && !t.IsAbstract))
        {
            var id = type.GetCustomAttribute<MigrationAttribute>()?.Id;
            if (id is null) continue;
            yield return (id, (Migration)Activator.CreateInstance(type)!);
        }
    }

    private static IEnumerable<string> Findings(Migration migration)
    {
        foreach (var op in migration.UpOperations)
        {
            switch (op)
            {
                case DropTableOperation d: yield return $"DROP TABLE {d.Name}"; break;
                case DropColumnOperation d: yield return $"DROP COLUMN {d.Table}.{d.Name}"; break;
                case DeleteDataOperation d: yield return $"DELETE DATA {d.Table}"; break;
                case SqlOperation sql:
                    var text = sql.Sql.ToUpperInvariant();
                    foreach (var word in new[] { "DROP TABLE", "DROP COLUMN", "DELETE ", "TRUNCATE", "DROP DATABASE" })
                        if (text.Contains(word)) yield return $"SQL contains {word.Trim()}";
                    break;
            }
        }
    }

    [Fact]
    public void Migrations_exist_and_the_scan_can_see_them()
    {
        Assert.True(All().Count() >= 5);
    }

    [Fact]
    public void No_migration_removes_or_empties_data_unless_it_was_reviewed()
    {
        var problems = new List<string>();
        foreach (var (id, migration) in All())
        {
            if (Reviewed.ContainsKey(id)) continue;
            problems.AddRange(Findings(migration).Select(f => $"{id}: {f}"));
        }
        Assert.True(problems.Count == 0, "These migrations could delete data on an upgrade. Review each with the owner, then list it in Reviewed with the reason:\n" + string.Join("\n", problems));
    }

    private sealed class Dropping : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn("X", "T");
            migrationBuilder.Sql("delete from Sales");
        }
    }

    [Fact]
    public void The_scan_really_catches_a_dropping_migration()
    {
        var found = Findings(new Dropping()).ToList();
        Assert.Contains(found, f => f.StartsWith("DROP COLUMN"));
        Assert.Contains(found, f => f.Contains("DELETE"));
    }
}
