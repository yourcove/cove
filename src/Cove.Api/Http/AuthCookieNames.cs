using System.Globalization;

namespace Cove.Api.Http;

internal static class AuthCookieNames
{
    public static string Access(HttpRequest request) => ForPort("cove_access_token", request);

    public static string BrowserBinding(HttpRequest request) => ForPort("cove_external_login_binding", request);

    // Cookies are shared across ports on a hostname. Use the public Host port so login,
    // refresh, logout and cookie-authenticated requests agree even behind a reverse proxy.
    private static string ForPort(string name, HttpRequest request)
    {
        var port = request.Host.Port ?? (request.IsHttps ? 443 : 80);
        return $"{name}_{port.ToString(CultureInfo.InvariantCulture)}";
    }
}
