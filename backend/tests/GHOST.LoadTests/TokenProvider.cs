namespace GHOST.LoadTests;

/// <summary>
/// Holds one user's bearer token and signs in again before it expires. The API allows a 1..30 minute access token, so a
/// 30 minute soak would otherwise start returning 401 halfway through.
/// </summary>
public sealed class TokenProvider
{
    private readonly GhostApi _api;
    private readonly string _username;
    private readonly string _password;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private string? _token;
    private DateTimeOffset _expiresAt = DateTimeOffset.MinValue;

    public TokenProvider(GhostApi api, string username, string password)
    {
        _api = api;
        _username = username;
        _password = password;
    }

    public string Username => _username;

    public async Task<string> GetAsync(CancellationToken ct)
    {
        if (TryCurrent(out var current)) return current!;

        await _gate.WaitAsync(ct);
        try
        {
            if (TryCurrent(out current)) return current!;

            var result = await _api.PostAsync("/api/auth/login", new { username = _username, password = _password }, null, ct);
            var token = result.String("accessToken");
            if (!result.IsSuccess || string.IsNullOrEmpty(token))
                throw new InvalidOperationException($"login failed for {_username}: {result.Describe()}");

            var expires = DateTimeOffset.TryParse(result.String("expiresAtUtc"), out var parsed)
                ? parsed
                : DateTimeOffset.UtcNow.AddMinutes(5);

            _token = token;
            _expiresAt = expires;
            return token;
        }
        finally
        {
            _gate.Release();
        }
    }

    private bool TryCurrent(out string? token)
    {
        token = _token;
        return token is not null && _expiresAt - DateTimeOffset.UtcNow > TimeSpan.FromSeconds(90);
    }
}
