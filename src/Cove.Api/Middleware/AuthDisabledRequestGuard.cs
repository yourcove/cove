using System.Net;
using System.Net.Sockets;
using Cove.Core.Interfaces;

namespace Cove.Api.Middleware;

public static class AuthDisabledRequestGuard
{
    public static bool IsTrustedLocalRequest(HttpContext context, AuthConfig authConfig)
    {
        var effectiveHost = GetEffectiveHost(context);

        // An operator can explicitly allowlist the hostname(s) they serve Cove on so
        // they can intentionally run with auth disabled behind a trusted reverse proxy
        // (e.g. nginx ingress) on a custom public domain. A matching host is trusted
        // regardless of client IP, since behind such a proxy the effective remote
        // address resolves to the real (public) client and would otherwise never pass.
        if (IsExplicitlyTrustedHost(effectiveHost, authConfig.TrustedHosts))
            return true;

        return IsTrustedLocalAddress(GetEffectiveRemoteAddress(context, authConfig))
            && ReportsOnlyLocalAddresses(context, authConfig.KnownProxies)
            && IsTrustedLocalHost(effectiveHost);
    }

    /// <summary>
    /// The client address that the nearest trusted proxy reported, or the address of the connection.
    /// A proxy appends the address it saw to the X-Forwarded-For it received, so this reads the header
    /// from the right and goes further left only past addresses configured in
    /// <see cref="AuthConfig.KnownProxies"/>. It uses no other header, because a proxy that does not
    /// set one passes on what the client wrote. Peers on private addresses are trusted as proxies
    /// without configuration, so a client can still choose this address when it connects directly from
    /// a private address, or when the proxy passes on X-Forwarded-For without adding to it.
    /// </summary>
    public static IPAddress? GetEffectiveRemoteAddress(HttpContext context, AuthConfig authConfig)
    {
        var address = NormalizeAddress(context.Connection.RemoteIpAddress);
        if (address is null || !CanTrustForwardedHeaders(address, authConfig.KnownProxies))
            return address;

        var hops = context.Request.Headers["X-Forwarded-For"].ToString().Split(',');
        for (var i = hops.Length - 1; i >= 0; i--)
        {
            // Some proxies add the client's port.
            if (!IPEndPoint.TryParse(hops[i].Trim(), out var hop))
                break;

            address = NormalizeAddress(hop.Address)!;
            if (!IsKnownProxy(address, authConfig.KnownProxies))
                break;
        }

        return address;
    }

    /// <summary>
    /// The client address to key a rate limit on. A public IPv6 address is reduced to its /64 network,
    /// because one client usually has all the addresses in it.
    /// </summary>
    public static IPAddress? GetRateLimitAddress(HttpContext context, AuthConfig authConfig)
        => ToRateLimitNetwork(GetEffectiveRemoteAddress(context, authConfig));

    private static IPAddress? ToRateLimitNetwork(IPAddress? address)
    {
        if (address?.AddressFamily != AddressFamily.InterNetworkV6 || IsTrustedLocalAddress(address))
            return address;

        var bytes = address.GetAddressBytes();
        Array.Clear(bytes, 8, 8);
        return new IPAddress(bytes);
    }

    private static bool CanTrustForwardedHeaders(IPAddress address, IEnumerable<string> knownProxies)
    {
        return IsKnownProxy(address, knownProxies) || IsTrustedLocalAddress(address);
    }

    /// <summary>
    /// Whether no forwarding header names a client outside the local network. This reads every header a
    /// proxy may use, because a proxy that sends only X-Real-IP would otherwise make all its clients look
    /// local. A client can add a false address but not remove the one its proxy reports, so a false
    /// address can only make the request less trusted. A value that is not an address, such as "unknown",
    /// is ignored like a missing header, so a proxy that hides its clients does not cause a lockdown.
    /// A known proxy may appear among the hops, but not in the CDN headers: those name the client, and
    /// other customers of a CDN can send requests from its addresses.
    /// </summary>
    private static bool ReportsOnlyLocalAddresses(HttpContext context, IEnumerable<string> knownProxies)
        => GetReportedAddresses(context, "CF-Connecting-IP", "True-Client-IP").All(reported => IsLocalOrUnreadable(reported, []))
            && GetReportedAddresses(context, "X-Forwarded-For", "X-Real-IP").Concat(GetForwardedForAddresses(context))
                .All(reported => IsLocalOrUnreadable(reported, knownProxies));

    private static bool IsLocalOrUnreadable(string reported, IEnumerable<string> knownProxies)
        => !IPEndPoint.TryParse(reported, out var endpoint)
            || IsTrustedLocalAddress(endpoint.Address)
            || IsKnownProxy(NormalizeAddress(endpoint.Address)!, knownProxies);

    private const StringSplitOptions TrimmedEntries = StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries;

    private static IEnumerable<string> GetReportedAddresses(HttpContext context, params string[] headerNames)
        => headerNames.SelectMany(name => context.Request.Headers[name].ToString().Split(',', TrimmedEntries));

    private static IEnumerable<string> GetForwardedForAddresses(HttpContext context)
        => context.Request.Headers["Forwarded"].ToString().Split([',', ';'], TrimmedEntries)
            .Where(segment => segment.StartsWith("for=", StringComparison.OrdinalIgnoreCase))
            .Select(segment => segment[4..].Trim().Trim('"'));

    private static string? GetEffectiveHost(HttpContext context)
    {
        var forwardedHost = context.Request.Headers["X-Forwarded-Host"].ToString();
        if (!string.IsNullOrWhiteSpace(forwardedHost))
            return forwardedHost.Split(',')[0].Trim();

        foreach (var forwardedEntry in context.Request.Headers["Forwarded"].ToString().Split(','))
        {
            foreach (var segment in forwardedEntry.Split(';'))
            {
                var trimmed = segment.Trim();
                if (trimmed.StartsWith("host=", StringComparison.OrdinalIgnoreCase))
                    return trimmed[5..].Trim().Trim('"');
            }
        }

        return context.Request.Host.Host;
    }

    public static bool IsTrustedLocalAddress(IPAddress? address)
    {
        if (address is null)
            return false;

        address = NormalizeAddress(address);

        if (address is null)
            return false;

        if (IPAddress.IsLoopback(address))
            return true;

        return address.AddressFamily switch
        {
            AddressFamily.InterNetwork => IsTrustedIpv4(address),
            AddressFamily.InterNetworkV6 => IsTrustedIpv6(address),
            _ => false,
        };
    }

    private static bool IsTrustedIpv4(IPAddress address)
    {
        var bytes = address.GetAddressBytes();

        return bytes[0] switch
        {
            10 => true,
            172 when bytes[1] is >= 16 and <= 31 => true,
            192 when bytes[1] == 168 => true,
            169 when bytes[1] == 254 => true,
            _ => false,
        };
    }

    private static bool IsTrustedIpv6(IPAddress address)
    {
        if (address.IsIPv6LinkLocal || address.IsIPv6SiteLocal)
            return true;

        var bytes = address.GetAddressBytes();
        return (bytes[0] & 0xfe) == 0xfc;
    }

    private static bool IsExplicitlyTrustedHost(string? rawHost, IEnumerable<string>? trustedHosts)
    {
        if (trustedHosts is null)
            return false;

        var host = NormalizeHost(rawHost);
        if (string.IsNullOrEmpty(host))
            return false;

        foreach (var rawEntry in trustedHosts)
        {
            var entry = rawEntry?.Trim().ToLowerInvariant();
            if (string.IsNullOrEmpty(entry))
                continue;

            if (entry == "*")
                return true;

            if (entry.StartsWith("*.", StringComparison.Ordinal))
            {
                var suffix = entry[1..]; // ".example.com"
                if (host.EndsWith(suffix, StringComparison.Ordinal) && host.Length > suffix.Length)
                    return true;
                continue;
            }

            if (string.Equals(host, entry, StringComparison.Ordinal))
                return true;
        }

        return false;
    }

    private static string? NormalizeHost(string? rawHost)
    {
        if (string.IsNullOrWhiteSpace(rawHost))
            return null;

        var host = rawHost.Trim().Trim('[', ']').ToLowerInvariant();
        var colonIndex = host.LastIndexOf(':');
        if (colonIndex > -1 && host.Count(ch => ch == ':') == 1)
            host = host[..colonIndex];

        return host;
    }

    private static bool IsTrustedLocalHost(string? rawHost)
    {
        if (string.IsNullOrWhiteSpace(rawHost))
            return true;

        var host = NormalizeHost(rawHost);
        if (string.IsNullOrEmpty(host))
            return true;

        if (host is "localhost" or "0.0.0.0" or "::" or "::1")
            return true;

        if (host.EndsWith(".localhost", StringComparison.Ordinal)
            || host.EndsWith(".local", StringComparison.Ordinal)
            || host.EndsWith(".home.arpa", StringComparison.Ordinal))
            return true;

        if (!host.Contains('.', StringComparison.Ordinal) && !host.Contains(':', StringComparison.Ordinal))
            return true;

        return IPAddress.TryParse(host, out var address) && IsTrustedLocalAddress(address);
    }

    private static bool IsKnownProxy(IPAddress address, IEnumerable<string> knownProxies)
    {
        foreach (var rawEntry in knownProxies ?? [])
        {
            var entry = rawEntry.Trim();
            if (entry.Length == 0)
                continue;

            if (entry.Contains('/', StringComparison.Ordinal))
            {
                if (IsInCidr(address, entry))
                    return true;
                continue;
            }

            if (IPAddress.TryParse(entry, out var proxyAddress)
                && NormalizeAddress(proxyAddress)?.Equals(address) == true)
                return true;
        }

        return false;
    }

    private static bool IsInCidr(IPAddress address, string cidr)
    {
        var separator = cidr.IndexOf('/');
        if (separator <= 0 || separator == cidr.Length - 1)
            return false;

        if (!IPAddress.TryParse(cidr[..separator], out var networkAddress)
            || !int.TryParse(cidr[(separator + 1)..], out var prefixLength))
            return false;

        address = NormalizeAddress(address)!;
        networkAddress = NormalizeAddress(networkAddress)!;

        if (address.AddressFamily != networkAddress.AddressFamily)
            return false;

        var addressBytes = address.GetAddressBytes();
        var networkBytes = networkAddress.GetAddressBytes();
        var totalBits = addressBytes.Length * 8;
        if (prefixLength < 0 || prefixLength > totalBits)
            return false;

        var fullBytes = prefixLength / 8;
        for (var i = 0; i < fullBytes; i++)
        {
            if (addressBytes[i] != networkBytes[i])
                return false;
        }

        var remainingBits = prefixLength % 8;
        if (remainingBits == 0)
            return true;

        var mask = (byte)(0xff << (8 - remainingBits));
        return (addressBytes[fullBytes] & mask) == (networkBytes[fullBytes] & mask);
    }

    private static IPAddress? NormalizeAddress(IPAddress? address)
    {
        if (address is null)
            return null;

        return address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
    }
}