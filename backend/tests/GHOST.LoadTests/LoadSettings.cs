using System.Globalization;

namespace GHOST.LoadTests;

public enum LoadProfile
{
    Smoke,
    Standard,
    Extended,
    Soak
}

/// <summary>
/// Everything the run needs, read from the environment the CI job sets. Nothing here has a default that could point at
/// a real venue: the API must be loopback and the database must be a throwaway GHOST_E2E_&lt;run id&gt; (TargetGuard).
/// </summary>
public sealed class LoadSettings
{
    public required string ApiBaseUrl { get; init; }
    public required string ConnectionString { get; init; }
    public required string ConfirmDatabase { get; init; }
    public required string Password { get; init; }
    public required LoadProfile Profile { get; init; }
    public required string OutputDirectory { get; init; }
    public required string RunId { get; init; }
    public int Copies { get; init; } = 6;
    public bool RunConsistency { get; init; } = true;

    public TimeSpan RampUp => Profile switch
    {
        LoadProfile.Smoke => TimeSpan.FromSeconds(15),
        LoadProfile.Standard => TimeSpan.FromSeconds(45),
        LoadProfile.Extended => TimeSpan.FromMinutes(2),
        _ => TimeSpan.FromMinutes(3)
    };

    public TimeSpan Hold => Profile switch
    {
        LoadProfile.Smoke => TimeSpan.FromSeconds(45),
        LoadProfile.Standard => TimeSpan.FromMinutes(4.25),
        LoadProfile.Extended => TimeSpan.FromMinutes(13),
        _ => TimeSpan.FromMinutes(27)
    };

    public TimeSpan Duration => RampUp + Hold;

    public static LoadSettings FromEnvironment(string[] args)
    {
        var api = Environment.GetEnvironmentVariable("GHOST_LOAD_API_URL") ?? "http://localhost:5153";
        var cs = Environment.GetEnvironmentVariable("GHOST_LOAD_CONNECTION_STRING")
                 ?? Environment.GetEnvironmentVariable("ConnectionStrings__DefaultConnection")
                 ?? string.Empty;
        var confirm = Environment.GetEnvironmentVariable("GHOST_LOAD_CONFIRM_DATABASE") ?? string.Empty;
        var password = Environment.GetEnvironmentVariable("E2E_PASSWORD") ?? string.Empty;
        var output = Environment.GetEnvironmentVariable("GHOST_LOAD_OUT") ?? "load-results";
        var profileName = Environment.GetEnvironmentVariable("GHOST_LOAD_PROFILE") ?? "smoke";
        var copies = ParseInt(Environment.GetEnvironmentVariable("GHOST_LOAD_COPIES"), 6);
        var consistency = true;

        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--profile" when i + 1 < args.Length:
                    profileName = args[++i];
                    break;
                case "--copies" when i + 1 < args.Length:
                    copies = ParseInt(args[++i], copies);
                    break;
                case "--out" when i + 1 < args.Length:
                    output = args[++i];
                    break;
                case "--api" when i + 1 < args.Length:
                    api = args[++i];
                    break;
                case "--skip-consistency":
                    consistency = false;
                    break;
                case "--help":
                    throw new ArgumentException("usage: GHOST.LoadTests [--profile smoke|standard|extended|soak] [--copies N] [--out DIR] [--api URL] [--skip-consistency]");
            }
        }

        if (string.IsNullOrWhiteSpace(cs))
            throw new ArgumentException("GHOST_LOAD_CONNECTION_STRING is required: the run checks the database directly and refuses to touch anything but a throwaway GHOST_E2E_<run id> database.");
        if (string.IsNullOrEmpty(password))
            throw new ArgumentException("E2E_PASSWORD is required: it is the password of the CI-only e2e_admin and e2e_staff users.");
        if (copies < 1 || copies > 64)
            throw new ArgumentException("--copies must be between 1 and 64.");

        var profile = profileName.ToLowerInvariant() switch
        {
            "smoke" => LoadProfile.Smoke,
            "standard" => LoadProfile.Standard,
            "extended" => LoadProfile.Extended,
            "soak" => LoadProfile.Soak,
            _ => throw new ArgumentException($"Unknown profile '{profileName}'. Use smoke, standard, extended or soak.")
        };

        return new LoadSettings
        {
            ApiBaseUrl = api.TrimEnd('/'),
            ConnectionString = cs,
            ConfirmDatabase = confirm,
            Password = password,
            Profile = profile,
            OutputDirectory = output,
            RunId = DateTimeOffset.UtcNow.ToString("yyMMddHHmmss", CultureInfo.InvariantCulture),
            Copies = copies,
            RunConsistency = consistency
        };
    }

    private static int ParseInt(string? raw, int fallback) =>
        int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : fallback;
}
