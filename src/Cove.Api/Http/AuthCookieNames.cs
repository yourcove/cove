using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace Cove.Api.Http;

internal static class AuthCookieNames
{
    /// <summary>
    /// The access cookie name Cove used before cookie names carried the port. Cove no longer writes it,
    /// but reads it when the port-scoped cookie is absent, so a browser that signed in before an upgrade
    /// keeps loading media until its next token refresh writes the port-scoped cookie. The legacy cookie
    /// expires with the access token it carries, and signing out deletes it.
    /// </summary>
    public const string LegacyAccess = "cove_access_token";

    public static string Access(HttpRequest request) => ForPort(LegacyAccess, request);

    public static string BrowserBinding(HttpRequest request) => ForPort("cove_external_login_binding", request);

    /// <summary>
    /// Reads the access token from this port's cookie, falling back to the legacy unscoped cookie.
    /// </summary>
    public static bool TryGetAccessToken(HttpRequest request, [NotNullWhen(true)] out string? token) =>
        TryGetNonBlank(request, Access(request), out token)
        || TryGetNonBlank(request, LegacyAccess, out token);

    private static bool TryGetNonBlank(HttpRequest request, string name, [NotNullWhen(true)] out string? value)
    {
        if (request.Cookies.TryGetValue(name, out value) && !string.IsNullOrWhiteSpace(value))
            return true;

        value = null;
        return false;
    }

    // Browsers send a hostname's cookies to every port on it, so instances on different ports would
    // overwrite and delete each other's cookies. The port comes from the Host header, so instances
    // behind a reverse proxy stay apart only when the proxy forwards the Host header with its port.
    private static string ForPort(string name, HttpRequest request)
    {
        var port = request.Host.Port ?? (request.IsHttps ? 443 : 80);
        return $"{name}_{port.ToString(CultureInfo.InvariantCulture)}";
    }
}
