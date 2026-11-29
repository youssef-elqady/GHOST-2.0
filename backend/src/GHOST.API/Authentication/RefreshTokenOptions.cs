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
    /// <summary>Own cookie first. Only the admin portal may fall back to the staff cookie (an admin who signed in on the staff entry, or a staff user opening /admin); the staff portal never reads the admin cookie, so a signed-in admin tab never leaks into the staff screen.</summary>
    public static string? ReadRefreshCookie(Microsoft.AspNetCore.Http.HttpRequest request)
    {
        var own = CookieNameFor(request);
        if (request.Cookies.TryGetValue(own, out var v) && !string.IsNullOrEmpty(v)) { request.HttpContext.Items[UsedCookieItem] = own; return v; }
        if (own == AdminCookieName && request.Cookies.TryGetValue(CookieName, out var o) && !string.IsNullOrEmpty(o)) { request.HttpContext.Items[UsedCookieItem] = CookieName; return o; }
        return null;
    }
    private const string UsedCookieItem = "ghost.refresh.cookie";
    /// <summary>The cookie the token was read from keeps being the one that is rotated or cleared, so a fallback never leaves a stale cookie behind.</summary>
    public static string ResponseCookieNameFor(Microsoft.AspNetCore.Http.HttpRequest request) =>
        request.HttpContext.Items.TryGetValue(UsedCookieItem, out var n) && n is string name ? name : CookieNameFor(request);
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
