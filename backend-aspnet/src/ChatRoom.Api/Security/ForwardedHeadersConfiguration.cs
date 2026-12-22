using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.HttpOverrides;

namespace ChatRoom.Api.Security;

public static class ForwardedHeadersConfiguration
{
    public static void Configure(ForwardedHeadersOptions options, IConfiguration configuration)
    {
        options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
        options.ForwardLimit = configuration.GetValue<int?>("ForwardedHeaders:ForwardLimit") ?? 1;
        if (options.ForwardLimit is < 1 or > 10)
            throw new InvalidOperationException("ForwardedHeaders:ForwardLimit must be between 1 and 10.");

        options.KnownProxies.Clear();
        options.KnownIPNetworks.Clear();

        foreach (var value in Values(configuration, "ForwardedHeaders:KnownProxies"))
        {
            if (!IPAddress.TryParse(value, out var address))
                throw new InvalidOperationException($"ForwardedHeaders:KnownProxies contains an invalid IP address: '{value}'.");
            options.KnownProxies.Add(address);
        }

        foreach (var value in Values(configuration, "ForwardedHeaders:KnownNetworks"))
        {
            if (!System.Net.IPNetwork.TryParse(value, out var network))
                throw new InvalidOperationException($"ForwardedHeaders:KnownNetworks contains an invalid CIDR network: '{value}'.");
            options.KnownIPNetworks.Add(network);
        }

        // Fail-closed: if no trusted proxies or networks are configured, do not
        // process forwarded headers at all. Client-supplied X-Forwarded-For and
        // X-Forwarded-Proto headers are ignored, preserving the direct connection
        // IP and scheme. This prevents IP spoofing in unconfigured production
        // deployments behind no reverse proxy.
        if (options.KnownProxies.Count == 0 && options.KnownIPNetworks.Count == 0)
        {
            options.ForwardedHeaders = ForwardedHeaders.None;
        }
    }

    private static IEnumerable<string> Values(IConfiguration configuration, string key)
    {
        var scalar = configuration[key];
        if (!string.IsNullOrWhiteSpace(scalar))
        {
            foreach (var value in scalar.Split([',', ';'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
                yield return value;
        }

        foreach (var child in configuration.GetSection(key).GetChildren())
        {
            if (!string.IsNullOrWhiteSpace(child.Value)) yield return child.Value.Trim();
        }
    }
}
