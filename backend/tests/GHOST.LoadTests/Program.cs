using GHOST.LoadTests;
using NBomber.Contracts.Stats;
using NBomber.CSharp;

Console.WriteLine("GHOST load and concurrency test");
Console.WriteLine("  premise: SQL Server (not SQLite), one API, one machine; throwaway database only");

LoadSettings settings;
try
{
    settings = LoadSettings.FromEnvironment(args);
}
catch (Exception exception)
{
    Console.Error.WriteLine("Configuration: " + exception.Message);
    return 2;
}

Console.WriteLine($"  profile {settings.Profile} ({(int)settings.Duration.TotalMinutes} min), {settings.Copies} users, run {settings.RunId}");

string database;
try
{
    database = await TargetGuard.VerifyAsync(settings);
}
catch (Exception exception)
{
    Console.Error.WriteLine("Refused: " + exception.Message);
    return 2;
}

using var api = new GhostApi(settings.ApiBaseUrl);
var admin = new TokenProvider(api, "e2e_admin", settings.Password);
var staff = new TokenProvider(api, "e2e_staff", settings.Password);

LoadEnvironment environment;
try
{
    Console.WriteLine("Preparing the throwaway database...");
    environment = await EnvironmentSetup.PrepareAsync(settings, api, admin, staff);
}
catch (Exception exception)
{
    Console.Error.WriteLine("Setup failed: " + exception.Message);
    return 3;
}

// Phase 1: the database alone. A separate run, so the generator's own SQL traffic cannot distort the API numbers.
NodeStats? databasePhase = null;
if (!args.Contains("--skip-db-phase"))
{
    Console.WriteLine();
    Console.WriteLine("Phase 1: database pressure (no API in the path)");
    databasePhase = NBomberRunner
        .RegisterScenarios(Scenarios.DatabaseRead(settings, environment, settings.ConnectionString))
        .WithTestName("GHOST database pressure " + settings.Profile)
        .WithReportFolder(Path.Combine(settings.OutputDirectory, "db-phase"))
        .WithReportFormats(ReportFormat.Html, ReportFormat.Md)
        .Run();
}

// Phase 2: the API under load.
Console.WriteLine();
Console.WriteLine("Phase 2: API pressure");
var state = new RunState();
var apiPhase = NBomberRunner
    .RegisterScenarios(Scenarios.Build(settings, environment, api, state))
    .WithTestName("GHOST API load " + settings.Profile)
    .WithReportFolder(Path.Combine(settings.OutputDirectory, "api-phase"))
    .WithReportFormats(ReportFormat.Html, ReportFormat.Md)
    .Run();

// Phase 3: the checks that matter more than throughput.
var findings = new List<Finding>();
if (settings.RunConsistency)
{
    Console.WriteLine();
    Console.WriteLine("Phase 3: consistency checks");
    findings = await ConsistencyChecks.RunAsync(settings, environment, api, state, database);
}

await LoadReport.WriteAsync(settings, environment, database, databasePhase, apiPhase, state, findings);

// Also put the report on the job summary, so a failed run is readable on its own page instead of only in an artifact.
var summaryPath = Environment.GetEnvironmentVariable("GITHUB_STEP_SUMMARY");
if (!string.IsNullOrEmpty(summaryPath))
{
    try
    {
        await File.AppendAllTextAsync(summaryPath, await File.ReadAllTextAsync(Path.Combine(settings.OutputDirectory, "load-report.md")));
    }
    catch (Exception exception)
    {
        Console.Error.WriteLine("Could not write the job summary: " + exception.Message);
    }
}

var defects = findings.Count(finding => !finding.Passed && finding.Severity == "defect");
Console.WriteLine(defects == 0 ? "Verdict: no defect found." : $"Verdict: {defects} defect(s) found.");
return defects == 0 ? 0 : 1;
