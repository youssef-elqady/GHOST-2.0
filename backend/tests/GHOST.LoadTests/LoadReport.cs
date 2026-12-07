using System.Globalization;
using System.Text;
using System.Text.Json;
using NBomber.Contracts.Stats;

namespace GHOST.LoadTests;

/// <summary>
/// The report a person reads: what was run, how fast each path answered, where it broke, and whether the venue's money
/// and stock rules held while the requests overlapped. Written next to NBomber's own HTML report.
/// </summary>
public static class LoadReport
{
    public static async Task WriteAsync(
        LoadSettings settings,
        LoadEnvironment env,
        string database,
        NodeStats? databasePhase,
        NodeStats apiPhase,
        RunState state,
        List<Finding> findings,
        CancellationToken ct = default)
    {
        Directory.CreateDirectory(settings.OutputDirectory);
        await File.WriteAllTextAsync(Path.Combine(settings.OutputDirectory, "load-report.md"),
            Build(settings, env, database, databasePhase, apiPhase, state, findings), ct);

        var json = JsonSerializer.Serialize(new
        {
            runId = settings.RunId,
            profile = settings.Profile.ToString().ToLowerInvariant(),
            database,
            api = settings.ApiBaseUrl,
            copies = settings.Copies,
            durationSeconds = (int)settings.Duration.TotalSeconds,
            checkouts = new
            {
                attempts = state.Attempts,
                created = state.Created,
                refused = state.Refused,
                serverErrors = state.ServerErrors,
                expectedRevenue = state.ExpectedRevenue
            },
            scenarios = Describe(apiPhase),
            databasePhase = databasePhase is null ? Array.Empty<object>() : Describe(databasePhase),
            findings = findings.Select(f => new { f.Code, f.Title, f.Passed, f.Detail, f.Severity })
        }, new JsonSerializerOptions { WriteIndented = true });
        await File.WriteAllTextAsync(Path.Combine(settings.OutputDirectory, "load-report.json"), json, ct);

        Console.WriteLine();
        Console.WriteLine("Report: " + Path.Combine(settings.OutputDirectory, "load-report.md"));
    }

    private static string Build(
        LoadSettings settings,
        LoadEnvironment env,
        string database,
        NodeStats? databasePhase,
        NodeStats apiPhase,
        RunState state,
        List<Finding> findings)
    {
        var text = new StringBuilder();
        text.AppendLine("# GHOST load and concurrency report");
        text.AppendLine();
        text.AppendLine($"- Run `{settings.RunId}`, profile **{settings.Profile.ToString().ToLowerInvariant()}** ({(int)settings.Duration.TotalMinutes} min: {(int)settings.RampUp.TotalSeconds}s ramp then hold, {settings.Copies} virtual users per scenario)");
        text.AppendLine($"- API {settings.ApiBaseUrl}, database `{database}` on the runner's loopback (throwaway)");
        text.AppendLine($"- Started (UTC) {state.StartedAt:u}");
        text.AppendLine();
        text.AppendLine("## Premise");
        text.AppendLine();
        text.AppendLine("- GHOST stores its data in **SQL Server** through EF Core, not SQLite. The request said SQLite; this run corrects that premise.");
        text.AppendLine("- GHOST is a **single-PC system**: one API process, one database, one till. Concurrency here means parallel HTTP requests against that one environment, not many devices. It shows where the system starts to queue or fail, not a multi-tenant scale-out.");
        text.AppendLine("- The database is created inside the CI run (`GHOST_E2E_<run id>`), seeded with the venue's starting data, and thrown away with the runner. No real database, no customer data, no product change.");
        text.AppendLine();
        text.AppendLine("## Environment");
        text.AppendLine();
        foreach (var note in env.Notes) text.AppendLine("- " + note);
        text.AppendLine();
        text.AppendLine("## Database pressure (no API in the path)");
        text.AppendLine();
        if (databasePhase is null)
        {
            text.AppendLine("Not run.");
        }
        else
        {
            AppendTable(text, databasePhase);
            text.AppendLine();
            text.AppendLine("This is the ceiling: one indexed read straight on SQL Server. The API read scenarios below include everything the API adds on top of it.");
        }
        text.AppendLine();
        text.AppendLine("## API pressure");
        text.AppendLine();
        AppendTable(text, apiPhase);
        text.AppendLine();
        text.AppendLine("### Checkout outcomes");
        text.AppendLine();
        text.AppendLine($"- Attempts {state.Attempts}, created {state.Created}, refused by a business rule {state.Refused}, server errors or timeouts {state.ServerErrors}");
        text.AppendLine($"- Revenue the oracle expects from those {state.Created} invoices: {state.ExpectedRevenue:0.00} EGP");
        if (!state.Refusals.IsEmpty)
        {
            text.AppendLine();
            text.AppendLine("Refusals by message:");
            text.AppendLine();
            foreach (var (reason, count) in state.Refusals.OrderByDescending(pair => pair.Value).Take(10))
                text.AppendLine($"- {count} x {reason}");
        }
        text.AppendLine();
        text.AppendLine("## Consistency checks (read straight from the database)");
        text.AppendLine();
        text.AppendLine("| check | result | evidence |");
        text.AppendLine("| --- | --- | --- |");
        foreach (var finding in findings)
            text.AppendLine($"| {finding.Code} {finding.Title} | {(finding.Passed ? "PASS" : "FAIL")} | {Escape(finding.Detail)} |");
        text.AppendLine();

        var defects = findings.Where(f => !f.Passed && f.Severity == "defect").ToList();
        text.AppendLine("## Verdict");
        text.AppendLine();
        if (defects.Count == 0)
            text.AppendLine("No defect found: the rules held under parallel load, no invoice was charged twice, no unit was sold twice, and no sellable product went negative.");
        else
        {
            text.AppendLine($"{defects.Count} defect(s) found under concurrency:");
            text.AppendLine();
            foreach (var defect in defects) text.AppendLine($"- **{defect.Code} {defect.Title}**: {defect.Detail}");
        }
        text.AppendLine();
        text.AppendLine("## Limits of this run");
        text.AppendLine();
        text.AppendLine("- The load generator runs on the same machine as the API and the database in CI, so it competes for CPU with the system under test. Treat the numbers as a comparison between paths, not as absolute capacity for the venue's PC.");
        text.AppendLine("- The sale path takes an exclusive lock on the shift row, so parallel checkouts queue behind each other by design. That is correct for one till; it also means checkout throughput is bounded by that lock, not by CPU or SQL Server.");
        text.AppendLine("- SQL Server Developer Edition in a container is not the venue's SQL Server Express; timings will differ on the real machine.");
        return text.ToString();
    }

    private static void AppendTable(StringBuilder text, NodeStats stats)
    {
        text.AppendLine("| scenario | requests | RPS | ok | fail | error rate | p50 ms | p95 ms | p99 ms |");
        text.AppendLine("| --- | --- | --- | --- | --- | --- | --- | --- | --- |");
        foreach (var scenario in stats.ScenarioStats.OrderBy(s => s.ScenarioName, StringComparer.Ordinal))
        {
            var total = scenario.AllRequestCount;
            var errorRate = total == 0 ? 0 : (double)scenario.AllFailCount / total * 100;
            text.AppendLine(string.Format(CultureInfo.InvariantCulture,
                "| {0} | {1} | {2:0.0} | {3} | {4} | {5:0.0}% | {6:0.0} | {7:0.0} | {8:0.0} |",
                scenario.ScenarioName, total, scenario.Ok.Request.RPS, scenario.AllOkCount, scenario.AllFailCount, errorRate,
                scenario.Ok.Latency.Percent50, scenario.Ok.Latency.Percent95, scenario.Ok.Latency.Percent99));
        }

        var codes = stats.ScenarioStats
            .SelectMany(s => s.Ok.StatusCodes.Concat(s.Fail.StatusCodes))
            .GroupBy(c => c.StatusCode)
            .OrderByDescending(g => g.Sum(c => c.Count))
            .Take(8)
            .ToList();
        if (codes.Count == 0) return;
        text.AppendLine();
        text.AppendLine("Status codes: " + string.Join(", ", codes.Select(g => g.Key + " x" + g.Sum(c => c.Count))));
    }

    private static object[] Describe(NodeStats stats) =>
        stats.ScenarioStats.Select(s => (object)new
        {
            scenario = s.ScenarioName,
            requests = s.AllRequestCount,
            ok = s.AllOkCount,
            fail = s.AllFailCount,
            rps = Math.Round(s.Ok.Request.RPS, 1),
            p50 = Math.Round(s.Ok.Latency.Percent50, 1),
            p95 = Math.Round(s.Ok.Latency.Percent95, 1),
            p99 = Math.Round(s.Ok.Latency.Percent99, 1),
            statusCodes = s.Ok.StatusCodes.Concat(s.Fail.StatusCodes)
                .GroupBy(c => c.StatusCode)
                .ToDictionary(g => g.Key, g => g.Sum(c => c.Count))
        }).ToArray();

    private static string Escape(string value) => value.Replace("|", "\\|").Replace("\r", " ").Replace("\n", " ");
}
