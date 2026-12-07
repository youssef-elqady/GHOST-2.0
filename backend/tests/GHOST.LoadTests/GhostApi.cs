using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

namespace GHOST.LoadTests;

/// <summary>
/// Thin HTTP client over the real API. Every call returns the status, the body and the elapsed time, so the scenarios
/// can report latency and refusals instead of hiding them behind an exception.
/// </summary>
public sealed class GhostApi : IDisposable
{
    private readonly HttpClient _http;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public GhostApi(string baseUrl)
    {
        _http = new HttpClient(new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            MaxConnectionsPerServer = 256
        })
        {
            BaseAddress = new Uri(baseUrl.TrimEnd('/') + "/"),
            Timeout = TimeSpan.FromSeconds(30)
        };
        _http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        _http.DefaultRequestHeaders.Add("X-GHOST-Request", "1");
        _http.DefaultRequestHeaders.Add("User-Agent", "GHOST.LoadTests/1.0");
    }

    public Task<ApiResult> GetAsync(string path, string? token, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Get, path, null, token, ct);

    public Task<ApiResult> PostAsync(string path, object? body, string? token, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Post, path, body, token, ct);

    public Task<ApiResult> PutAsync(string path, object? body, string? token, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Put, path, body, token, ct);

    public async Task<ApiResult> SendAsync(HttpMethod method, string path, object? body, string? token, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, path.TrimStart('/'));
        if (token is not null)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (body is not null)
        {
            var json = JsonSerializer.Serialize(body, Json);
            request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        }

        var started = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseContentRead, ct);
            var text = await response.Content.ReadAsStringAsync(ct);
            started.Stop();
            var error = ExtractError(text);
            return new ApiResult((int)response.StatusCode, text, response.IsSuccessStatusCode ? null : error, Encoding.UTF8.GetByteCount(text), started.Elapsed, path);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            started.Stop();
            return new ApiResult(0, string.Empty, exception.GetType().Name + ": " + exception.Message, 0, started.Elapsed, path);
        }
    }

    private static string? ExtractError(string body)
    {
        if (string.IsNullOrWhiteSpace(body)) return "empty body";
        try
        {
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;
            if (root.ValueKind == JsonValueKind.Object)
            {
                foreach (var property in root.EnumerateObject())
                {
                    if (string.Equals(property.Name, "error", StringComparison.OrdinalIgnoreCase))
                        return property.Value.ValueKind == JsonValueKind.String ? property.Value.GetString() : property.Value.GetRawText();
                    if (string.Equals(property.Name, "title", StringComparison.OrdinalIgnoreCase) && property.Value.ValueKind == JsonValueKind.String)
                        return property.Value.GetString();
                }
            }
            return null;
        }
        catch (JsonException)
        {
            return body.Length > 300 ? body[..300] : body;
        }
    }

    public void Dispose() => _http.Dispose();
}
