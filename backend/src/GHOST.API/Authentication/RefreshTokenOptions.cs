namespace GHOST.API.Authentication;

public sealed record RefreshTokenOptions
{
    public const string SectionName = "Authentication:RefreshToken";
    public const string CookieName = "ghost_refresh";
    public const string AdminCookieName = "ghost_refresh_admin";
    public const string PortalHeaderName = "X-GHOST-Portal";
    /// <summary>Admin and staff screens keep separate refresh cookies, so both can be signed in in one browser.</summary>
    public static string CookieNameFor(Microsoft.AspNetCore.Http.HttpRequest request) =>
        string.Equals(request.Headers[PortalHeaderName].ToString(), "admin", StringComparison.OrdinalIgnoreCase) ? AdminCookieName : CookieName;
    /// <summary>Own cookie first; when the browser has only the other portal's cookie (an admin who signed in on the staff entry), use that one.</summary>
    public static string? ReadRefreshCookie(Microsoft.AspNetCore.Http.HttpRequest request)
    {
        var own = CookieNameFor(request);
        var other = own == AdminCookieName ? CookieName : AdminCookieName;
        return request.Cookies.TryGetValue(own, out var v) && !string.IsNullOrEmpty(v) ? v
            : request.Cookies.TryGetValue(other, out var o) ? o : null;
    }
    public const string CookiePath = "/api/auth";
    public const string RequestHeaderName = "X-GHOST-Request";
    public const string RequestHeaderValue = "1";

    /// <summary>Sliding lifetime of a single refresh token.</summary>
    public int SlidingLifetimeDays { get; init; } = 7;

    /// <summary>Absolute lifetime of a session family, counted from the initial login.</summary>
    public int AbsoluteLifetimeDays { get; init; } = 30;

    /// <summary>Exact browser origins allowed to call refresh/logout.</summary>
    public string[] AllowedOrigins { get; init; } =
    [
        "http://localhost:3000",
        "http://127.0.0.1:3000"
    ];
}
