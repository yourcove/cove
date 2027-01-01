using System.Net;
using System.Reflection;
using Cove.Api.Controllers;
using Cove.Core.Interfaces;
using Cove.Api.Middleware;
using Cove.Core.Auth;
using Cove.Core.Common;
using Cove.Data.Auth;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;

namespace Cove.Tests;

public class PasswordHasherTests
{
    [Fact]
    public void HashPassword_uses_argon2id_and_verifies()
    {
        var hash = PasswordHasher.HashPassword("correct horse battery staple");

        Assert.StartsWith("$argon2id$", hash, StringComparison.Ordinal);
        Assert.True(PasswordHasher.Verify("correct horse battery staple", hash, PasswordHasher.Algorithm));
        Assert.False(PasswordHasher.Verify("wrong", hash, PasswordHasher.Algorithm));
        Assert.False(PasswordHasher.NeedsRehash(hash, PasswordHasher.Algorithm));
    }

    [Fact]
    public void Verify_supports_bcrypt_and_requests_upgrade()
    {
        var bcryptHash = BCrypt.Net.BCrypt.HashPassword("hunter2", workFactor: 4);

        Assert.True(PasswordHasher.Verify("hunter2", bcryptHash, "bcrypt"));
        Assert.True(PasswordHasher.NeedsRehash(bcryptHash, "bcrypt"));
    }
}

public class AuthDisabledRequestGuardTests
{
    [Theory]
    [InlineData("127.0.0.1", true)]
    [InlineData("10.0.0.2", true)]
    [InlineData("172.16.0.5", true)]
    [InlineData("192.168.1.7", true)]
    [InlineData("8.8.8.8", false)]
    [InlineData("1.1.1.1", false)]
    public void Trusts_expected_ipv4_ranges(string address, bool expected)
    {
        Assert.Equal(expected, AuthDisabledRequestGuard.IsTrustedLocalAddress(IPAddress.Parse(address)));
    }

    [Theory]
    [InlineData("::1", true)]
    [InlineData("fc00::1", true)]
    [InlineData("fd12:3456:789a::1", true)]
    [InlineData("2001:4860:4860::8888", false)]
    public void Trusts_expected_ipv6_ranges(string address, bool expected)
    {
        Assert.Equal(expected, AuthDisabledRequestGuard.IsTrustedLocalAddress(IPAddress.Parse(address)));
    }

    [Fact]
    public void Uses_forwarded_for_only_from_configured_public_proxy()
    {
        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = IPAddress.Parse("198.51.100.10");
        context.Request.Host = new HostString("cove.local");
        context.Request.Headers["X-Forwarded-For"] = "8.8.8.8";

        var trustedProxyConfig = new AuthConfig { KnownProxies = ["198.51.100.10"] };
        var untrustedProxyConfig = new AuthConfig();

        Assert.Equal(IPAddress.Parse("8.8.8.8"), AuthDisabledRequestGuard.GetEffectiveRemoteAddress(context, trustedProxyConfig));
        Assert.Equal(IPAddress.Parse("198.51.100.10"), AuthDisabledRequestGuard.GetEffectiveRemoteAddress(context, untrustedProxyConfig));
        Assert.False(AuthDisabledRequestGuard.IsTrustedLocalRequest(context, trustedProxyConfig));
        Assert.False(AuthDisabledRequestGuard.IsTrustedLocalRequest(context, untrustedProxyConfig));
    }

    [Fact]
    public void Uses_forwarded_for_from_trusted_local_proxy_without_known_proxy_configuration()
    {
        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = IPAddress.Parse("10.0.0.10");
        context.Request.Host = new HostString("cove.local");
        context.Request.Headers["X-Forwarded-For"] = "8.8.8.8";

        Assert.Equal(IPAddress.Parse("8.8.8.8"), AuthDisabledRequestGuard.GetEffectiveRemoteAddress(context, new AuthConfig()));
        Assert.False(AuthDisabledRequestGuard.IsTrustedLocalRequest(context, new AuthConfig()));
    }

    [Fact]
    public void Supports_known_proxy_cidr_entries()
    {
        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = IPAddress.Parse("192.168.50.25");
        context.Request.Host = new HostString("cove.local");
        context.Request.Headers["X-Forwarded-For"] = "203.0.113.9";

        var config = new AuthConfig { KnownProxies = ["192.168.50.0/24"] };

        Assert.Equal(IPAddress.Parse("203.0.113.9"), AuthDisabledRequestGuard.GetEffectiveRemoteAddress(context, config));
    }

    [Theory]
    // An untrusted peer cannot choose its key.
    [InlineData("198.51.100.10", "203.0.113.9", "", "198.51.100.10")]
    // A local proxy needs no configuration, and only the address it appended counts.
    [InlineData("127.0.0.1", "203.0.113.9", "", "203.0.113.9")]
    [InlineData("::ffff:10.0.0.10", "1.2.3.4, 203.0.113.9", "", "203.0.113.9")]
    [InlineData("10.0.0.10", "1.2.3.4, 192.168.1.5", "", "192.168.1.5")]
    // Configured proxies in a chain are passed over.
    [InlineData("127.0.0.1", "1.2.3.4, 203.0.113.9, 198.51.100.10", "198.51.100.0/24", "203.0.113.9")]
    [InlineData("127.0.0.1", "1.2.3.4, 203.0.113.9, 198.51.100.10", "", "198.51.100.10")]
    // Ports are dropped, and an unreadable entry ends the walk.
    [InlineData("127.0.0.1", "203.0.113.9:51234", "", "203.0.113.9")]
    [InlineData("127.0.0.1", "[2001:db8::1]:51234", "", "2001:db8::")]
    // A public IPv6 client counts as its /64 network; local addresses stay whole.
    [InlineData("127.0.0.1", "2001:db8:1:2:3:4:5:6", "", "2001:db8:1:2::")]
    [InlineData("2001:db8:1:2:3:4:5:6", "", "", "2001:db8:1:2::")]
    [InlineData("127.0.0.1", "fd00::1:2", "", "fd00::1:2")]
    [InlineData("::1", "", "", "::1")]
    [InlineData("127.0.0.1", "203.0.113.9, unknown", "", "127.0.0.1")]
    [InlineData("127.0.0.1", "", "", "127.0.0.1")]
    public void Rate_limit_address_is_the_nearest_client_a_trusted_proxy_reported(
        string peer, string forwardedFor, string knownProxy, string expected)
    {
        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = IPAddress.Parse(peer);
        context.Request.Headers["X-Forwarded-For"] = forwardedFor;
        context.Request.Headers["X-Real-IP"] = "1.2.3.4";
        context.Request.Headers["CF-Connecting-IP"] = "1.2.3.4";

        Assert.Equal(
            IPAddress.Parse(expected),
            AuthDisabledRequestGuard.GetRateLimitAddress(context, new AuthConfig { KnownProxies = [knownProxy] }));
    }

    [Fact]
    public void Effective_address_ignores_values_the_client_wrote()
    {
        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = IPAddress.Parse("10.0.0.10");
        context.Request.Headers["X-Forwarded-For"] = "127.0.0.1, 203.0.113.9";
        foreach (var header in new[] { "X-Real-IP", "CF-Connecting-IP", "True-Client-IP" })
            context.Request.Headers[header] = "127.0.0.1";
        context.Request.Headers["Forwarded"] = "for=127.0.0.1";

        Assert.Equal(IPAddress.Parse("203.0.113.9"), AuthDisabledRequestGuard.GetEffectiveRemoteAddress(context, new AuthConfig()));
    }

    [Theory]
    // A client that adds a local address does not hide the public one its proxy reported.
    [InlineData("10.0.0.10", "X-Forwarded-For", "127.0.0.1, 203.0.113.9", "", "", false)]
    [InlineData("10.0.0.10", "X-Forwarded-For", "203.0.113.9", "X-Real-IP", "127.0.0.1", false)]
    [InlineData("10.0.0.10", "X-Real-IP", "203.0.113.9", "X-Forwarded-For", "127.0.0.1", false)]
    [InlineData("10.0.0.10", "X-Real-IP", "203.0.113.9", "CF-Connecting-IP", "127.0.0.1", false)]
    [InlineData("10.0.0.10", "Forwarded", "for=127.0.0.1, for=\"[2001:db8::1]:4711\";proto=https", "", "", false)]
    // One header is enough for a proxy that sends no X-Forwarded-For.
    [InlineData("10.0.0.10", "X-Real-IP", "203.0.113.9", "", "", false)]
    [InlineData("10.0.0.10", "CF-Connecting-IP", "203.0.113.9", "", "", false)]
    [InlineData("10.0.0.10", "True-Client-IP", "203.0.113.9", "", "", false)]
    [InlineData("10.0.0.10", "Forwarded", "for=203.0.113.9", "", "", false)]
    // A CDN's own address there is another customer of the CDN, even when its range is a known proxy.
    [InlineData("10.0.0.10", "X-Forwarded-For", "127.0.0.1, 198.51.100.10", "CF-Connecting-IP", "198.51.100.10", false)]
    // A proxy that hides its clients is treated like one that sends no address, but any address it does send counts.
    [InlineData("10.0.0.10", "X-Forwarded-For", "unknown", "", "", true)]
    [InlineData("10.0.0.10", "Forwarded", "for=_hidden", "", "", true)]
    [InlineData("10.0.0.10", "X-Forwarded-For", "203.0.113.9, unknown", "", "", false)]
    [InlineData("10.0.0.10", "X-Forwarded-For", "unknown", "X-Real-IP", "203.0.113.9", false)]
    // An untrusted peer cannot claim to be local.
    [InlineData("203.0.113.9", "X-Forwarded-For", "127.0.0.1", "", "", false)]
    [InlineData("203.0.113.9", "X-Real-IP", "127.0.0.1", "", "", false)]
    // Local clients stay trusted, directly and through local or configured proxies.
    [InlineData("192.168.1.5", "", "", "", "", true)]
    [InlineData("10.0.0.10", "X-Forwarded-For", "192.168.1.5", "X-Real-IP", "192.168.1.5", true)]
    [InlineData("10.0.0.10", "X-Forwarded-For", "192.168.1.5:51234", "", "", true)]
    [InlineData("10.0.0.10", "Forwarded", "for=\"[fd00::5]:4711\";proto=https", "", "", true)]
    [InlineData("10.0.0.10", "Forwarded", "proto=https;host=cove.local", "", "", true)]
    [InlineData("10.0.0.10", "X-Forwarded-For", "192.168.1.5, 198.51.100.10", "", "", true)]
    [InlineData("198.51.100.10", "X-Forwarded-For", "192.168.1.5", "", "", true)]
    [InlineData("198.51.100.10", "", "", "", "", false)]
    public void Request_is_local_only_when_every_reported_address_is(
        string peer, string header, string value, string secondHeader, string secondValue, bool expected)
    {
        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = IPAddress.Parse(peer);
        context.Request.Host = new HostString("cove.local");
        if (header.Length > 0)
            context.Request.Headers[header] = value;
        if (secondHeader.Length > 0)
            context.Request.Headers[secondHeader] = secondValue;

        Assert.Equal(expected, AuthDisabledRequestGuard.IsTrustedLocalRequest(
            context, new AuthConfig { KnownProxies = ["198.51.100.10"] }));
    }

    [Fact]
    public void Trusted_host_allowlist_makes_public_request_trusted_regardless_of_ip()
    {
        // Mirrors a k8s/nginx-ingress deployment: the connection is the private
        // ingress pod, X-Forwarded-For carries the real public client, and the host
        // is a custom public FQDN that would never pass the built-in host check.
        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = IPAddress.Parse("10.0.0.10");
        context.Request.Host = new HostString("cove.example.com");
        context.Request.Headers["X-Forwarded-For"] = "8.8.8.8";

        Assert.False(AuthDisabledRequestGuard.IsTrustedLocalRequest(context, new AuthConfig()));
        Assert.True(AuthDisabledRequestGuard.IsTrustedLocalRequest(
            context, new AuthConfig { TrustedHosts = ["cove.example.com"] }));
    }

    [Fact]
    public void Trusted_host_allowlist_honors_forwarded_host_header()
    {
        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = IPAddress.Parse("203.0.113.7");
        context.Request.Host = new HostString("internal-service");
        context.Request.Headers["X-Forwarded-Host"] = "cove.example.com";

        Assert.True(AuthDisabledRequestGuard.IsTrustedLocalRequest(
            context, new AuthConfig { TrustedHosts = ["cove.example.com"] }));
    }

    [Theory]
    [InlineData("cove.example.com", "*.example.com", true)]
    [InlineData("a.b.example.com", "*.example.com", true)]
    [InlineData("example.com", "*.example.com", false)]
    [InlineData("cove.example.org", "*.example.com", false)]
    [InlineData("anything.test", "*", true)]
    [InlineData("cove.example.com", "other.example.com", false)]
    public void Trusted_host_allowlist_matches_exact_wildcard_and_star(string host, string entry, bool expected)
    {
        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = IPAddress.Parse("203.0.113.7");
        context.Request.Host = new HostString(host);

        Assert.Equal(expected, AuthDisabledRequestGuard.IsTrustedLocalRequest(
            context, new AuthConfig { TrustedHosts = [entry] }));
    }
}

public class AuthorizationSurfaceTests
{
    [Fact]
    public void Library_folder_browsing_accepts_scan_or_file_read_permission()
    {
        var method = typeof(MetadataController).GetMethod(nameof(MetadataController.GetLibraryFolders));
        var permission = Assert.Single(method!.GetCustomAttributes<RequiresPermissionAttribute>());

        Assert.Equal(PermissionMode.Any, permission.Mode);
        Assert.Equal([Permissions.LibraryScan, Permissions.FilesRead], permission.Permissions);
        var probeChildren = Assert.Single(method!.GetParameters(), parameter => parameter.Name == "probeChildren");
        Assert.True(probeChildren.HasDefaultValue);
        Assert.Equal(true, probeChildren.DefaultValue);
    }

    [Fact]
    public void Filesystem_policy_is_available_to_group_viewers_and_library_browsers()
    {
        var method = typeof(MetadataController).GetMethod(nameof(MetadataController.GetFilesystemPolicy));
        var permission = Assert.Single(method!.GetCustomAttributes<RequiresPermissionAttribute>());

        Assert.Equal(PermissionMode.Any, permission.Mode);
        Assert.Equal([Permissions.LibraryScan, Permissions.FilesRead, Permissions.GroupsRead], permission.Permissions);
    }

    [Fact]
    public void Library_folder_containment_uses_platform_path_case_semantics()
    {
        var method = typeof(MetadataController).GetMethod("IsAtOrUnderPath", BindingFlags.NonPublic | BindingFlags.Static);
        Assert.NotNull(method);

        var contained = (bool)method.Invoke(null, ["/library/MEDIA/child", "/library/media"])!;

        Assert.Equal(FilesystemPaths.PathComparison == StringComparison.OrdinalIgnoreCase, contained);
    }

    [Fact]
    public void Library_folder_canonicalization_resolves_intermediate_symlinks()
    {
        if (OperatingSystem.IsWindows()) return;

        var method = typeof(MetadataController).GetMethod("ResolvePhysicalPath", BindingFlags.NonPublic | BindingFlags.Static);
        Assert.NotNull(method);
        var tempRoot = Directory.CreateTempSubdirectory("cove-library-folder-");
        try
        {
            var library = Directory.CreateDirectory(Path.Combine(tempRoot.FullName, "library"));
            var outside = Directory.CreateDirectory(Path.Combine(tempRoot.FullName, "outside"));
            Directory.CreateDirectory(Path.Combine(outside.FullName, "child"));
            Directory.CreateSymbolicLink(Path.Combine(library.FullName, "link"), outside.FullName);
            Directory.CreateSymbolicLink(Path.Combine(library.FullName, "alias"), outside.FullName);
            Directory.CreateSymbolicLink(Path.Combine(library.FullName, "chained"), Path.Combine(library.FullName, "alias", "child"));

            var canonical = (string)method.Invoke(null, [Path.Combine(library.FullName, "link", "child")])!;
            var chained = (string)method.Invoke(null, [Path.Combine(library.FullName, "chained")])!;

            Assert.Equal(Path.Combine(outside.FullName, "child").Replace('\\', '/'), canonical);
            Assert.Equal(Path.Combine(outside.FullName, "child").Replace('\\', '/'), chained);
        }
        finally
        {
            tempRoot.Delete(recursive: true);
        }
    }

    [Fact]
    public void Library_folder_child_resolution_reuses_the_resolved_parent_and_still_resolves_child_links()
    {
        if (OperatingSystem.IsWindows()) return;

        var method = typeof(MetadataController).GetMethod("ResolveChildPhysicalPath", BindingFlags.NonPublic | BindingFlags.Static);
        Assert.NotNull(method);
        var tempRoot = Directory.CreateTempSubdirectory("cove-library-child-");
        try
        {
            var physicalRoot = Directory.CreateDirectory(Path.Combine(tempRoot.FullName, "physical"));
            var logicalRoot = Path.Combine(tempRoot.FullName, "logical");
            Directory.CreateSymbolicLink(logicalRoot, physicalRoot.FullName);
            var regularChild = Directory.CreateDirectory(Path.Combine(physicalRoot.FullName, "regular"));
            var outside = Directory.CreateDirectory(Path.Combine(tempRoot.FullName, "outside"));
            Directory.CreateSymbolicLink(Path.Combine(physicalRoot.FullName, "linked"), outside.FullName);

            var regular = (string)method.Invoke(null, [Path.Combine(logicalRoot, "regular"), physicalRoot.FullName])!;
            var linked = (string)method.Invoke(null, [Path.Combine(logicalRoot, "linked"), physicalRoot.FullName])!;

            Assert.Equal(regularChild.FullName.Replace('\\', '/'), regular);
            Assert.Equal(outside.FullName.Replace('\\', '/'), linked);
        }
        finally
        {
            tempRoot.Delete(recursive: true);
        }
    }

    [Fact]
    public void Http_actions_declare_authorization_policy_or_explicit_anonymous_access()
    {
        var missing = typeof(CurrentPrincipalMiddleware).Assembly
            .GetTypes()
            .Where(type => !type.IsAbstract && typeof(ControllerBase).IsAssignableFrom(type))
            .SelectMany(type => type.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly)
                .Where(method => method.GetCustomAttributes<HttpMethodAttribute>(inherit: true).Any())
                .Where(method => !method.GetCustomAttributes<NonActionAttribute>(inherit: true).Any())
                .Where(method => !HasAuthMarker(type.GetCustomAttributes(inherit: true).OfType<Attribute>())
                    && !HasAuthMarker(method.GetCustomAttributes(inherit: true).OfType<Attribute>()))
                .Select(method => $"{type.Name}.{method.Name}"))
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();

        Assert.True(missing.Length == 0, "HTTP actions without an authorization marker: " + string.Join(", ", missing));
    }

    [Theory]
    [InlineData("GET", "/hubs/notifications", true)]
    [InlineData("POST", "/hubs/notifications", true)]
    [InlineData("GET", "/api/stream/video/1/hls/master.m3u8", true)]
    [InlineData("HEAD", "/api/stream/video/1/preview", true)]
    [InlineData("GET", "/api/audios/1/stream", true)]
    [InlineData("GET", "/api/texts/1/file", true)]
    [InlineData("GET", "/api/groups/2/image/front", true)]
    [InlineData("GET", "/api/auth/me", false)]
    [InlineData("GET", "/api/audios/1", false)]
    [InlineData("POST", "/api/stream/video/1", false)]
    public void Query_tokens_are_only_accepted_for_hubs_and_gettable_media_routes(string method, string path, bool expected)
    {
        var context = new DefaultHttpContext();
        context.Request.Method = method;
        context.Request.Path = path;

        Assert.Equal(expected, CurrentPrincipalMiddleware.AllowsQueryToken(context.Request));
    }

    [Theory]
    [InlineData("ai.faces", true)]
    [InlineData("plugin_1-2", true)]
    [InlineData("", false)]
    [InlineData(".", false)]
    [InlineData("..", false)]
    [InlineData("../outside", false)]
    [InlineData("sub/plugin", false)]
    [InlineData("sub\\plugin", false)]
    public void Plugin_ids_reject_path_traversal_and_nested_paths(string pluginId, bool expected)
    {
        Assert.Equal(expected, PluginsController.IsSafePluginId(pluginId));
    }

    [Fact]
    public void Plugin_directory_resolution_stays_inside_plugin_root()
    {
        var root = Path.Combine(Path.GetTempPath(), $"cove-plugin-root-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            Assert.True(PluginsController.TryResolvePluginDirectory(root, "ai.faces", out var resolved));

            var rootFullPath = Path.GetFullPath(root);
            var expectedPrefix = rootFullPath.EndsWith(Path.DirectorySeparatorChar)
                ? rootFullPath
                : rootFullPath + Path.DirectorySeparatorChar;
            Assert.StartsWith(expectedPrefix, resolved, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

            Assert.False(PluginsController.TryResolvePluginDirectory(root, "..", out _));
            Assert.False(PluginsController.TryResolvePluginDirectory(root, "../outside", out _));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static bool HasAuthMarker(IEnumerable<Attribute> attributes)
        => attributes.Any(attribute =>
            attribute is RequiresPermissionAttribute
                or AllowWithoutPermissionAttribute
                or AllowAnonymousAttribute
                or AuthorizeAttribute);
}

public class AccessCookieOptionsTests
{
    private static readonly DateTime Now = new(2026, 9, 19, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Access_cookie_lives_as_long_as_the_server_accepts_its_token()
    {
        var options = AuthController.AccessCookieOptions(Now.AddMinutes(15), Now, isHttps: true);

        Assert.Equal(TimeSpan.FromMinutes(15) + TokenService.AccessTokenClockSkew, options.MaxAge);
        Assert.Null(options.Expires);
        Assert.True(options.HttpOnly);
        Assert.True(options.Secure);
        Assert.Equal(SameSiteMode.Strict, options.SameSite);
        Assert.Equal("/", options.Path);
    }

    [Fact]
    public void Access_cookie_for_an_expired_token_covers_only_the_clock_skew()
    {
        var options = AuthController.AccessCookieOptions(Now.AddSeconds(-5), Now, isHttps: false);

        Assert.Equal(TokenService.AccessTokenClockSkew, options.MaxAge);
        Assert.False(options.Secure);
    }
}
