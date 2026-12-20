using System.Net;
using Cove.Api.Http;
using Microsoft.AspNetCore.Http;

namespace Cove.Tests;

public class AuthCookieNamesTests
{
    [Fact]
    public void Access_and_browser_binding_survive_sign_out_on_another_port()
    {
        var jar = new CookieContainer();
        var first = new Uri("http://localhost:5073");
        var second = new Uri("http://localhost:5074");
        var firstRequest = RequestFor(first);
        var secondRequest = RequestFor(second);

        // The jar, like a browser, sends a cookie set for one port to every port of the host, so a
        // shared name would let the second port overwrite and delete the first port's cookie.
        jar.SetCookies(first, "shared=first; Path=/");
        Assert.Equal("first", jar.GetCookies(second)["shared"]?.Value);

        foreach (var (firstName, secondName) in new[]
        {
            (AuthCookieNames.Access(firstRequest), AuthCookieNames.Access(secondRequest)),
            (AuthCookieNames.BrowserBinding(firstRequest), AuthCookieNames.BrowserBinding(secondRequest)),
        })
        {
            Assert.NotEqual(firstName, secondName);
            jar.SetCookies(first, $"{firstName}=first; Path=/");
            jar.SetCookies(second, $"{secondName}=second; Path=/");
            Assert.Equal("first", jar.GetCookies(first)[firstName]?.Value);
            Assert.Equal("second", jar.GetCookies(second)[secondName]?.Value);

            jar.SetCookies(second, $"{secondName}=; Path=/; Expires=Thu, 01 Jan 1970 00:00:00 GMT");
            Assert.Null(jar.GetCookies(second)[secondName]);
            Assert.Equal("first", jar.GetCookies(first)[firstName]?.Value);
        }
    }

    [Theory]
    [InlineData("http://localhost:5073", "cove_access_token_5073", "cove_external_login_binding_5073")]
    [InlineData("https://cove.example:8443", "cove_access_token_8443", "cove_external_login_binding_8443")]
    [InlineData("http://[::1]:5074", "cove_access_token_5074", "cove_external_login_binding_5074")]
    public void Names_carry_the_host_port(string address, string access, string browserBinding)
    {
        var request = RequestFor(new Uri(address));

        Assert.Equal(access, AuthCookieNames.Access(request));
        Assert.Equal(browserBinding, AuthCookieNames.BrowserBinding(request));
    }

    [Theory]
    [InlineData("http", 80)]
    [InlineData("https", 443)]
    public void Explicit_default_port_and_implicit_default_port_use_the_same_name(string scheme, int port)
    {
        var request = RequestFor(new Uri($"{scheme}://localhost"));
        var implicitName = AuthCookieNames.Access(request);
        request.Host = new HostString("localhost", port);
        Assert.Equal($"cove_access_token_{port}", implicitName);
        Assert.Equal(implicitName, AuthCookieNames.Access(request));
    }

    [Fact]
    public void Access_token_prefers_this_ports_cookie_over_the_legacy_one()
    {
        var request = RequestFor(new Uri("http://localhost:5073"));
        request.Headers.Cookie = $"{AuthCookieNames.LegacyAccess}=legacy; {AuthCookieNames.Access(request)}=scoped";

        Assert.True(AuthCookieNames.TryGetAccessToken(request, out var token));
        Assert.Equal("scoped", token);
    }

    [Fact]
    public void Access_token_falls_back_to_the_legacy_cookie_but_not_to_another_port()
    {
        var request = RequestFor(new Uri("http://localhost:5073"));
        request.Headers.Cookie = "cove_access_token_5074=other-port";
        Assert.False(AuthCookieNames.TryGetAccessToken(request, out _));

        request.Headers.Cookie = $"cove_access_token_5074=other-port; {AuthCookieNames.LegacyAccess}=legacy";
        Assert.True(AuthCookieNames.TryGetAccessToken(request, out var token));
        Assert.Equal("legacy", token);
    }

    private static HttpRequest RequestFor(Uri uri)
    {
        var request = new DefaultHttpContext().Request;
        request.Scheme = uri.Scheme;
        request.Host = new HostString(uri.Authority);
        return request;
    }
}
