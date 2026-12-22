using System.Net;
using ChatRoom.Api.Security;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ChatRoom.Tests;

public sealed class ForwardedHeadersTests
{
    [Fact]
    public async Task TrustedProxyMaySetForwardedClientAndScheme()
    {
        // Direct IP is a trusted proxy → X-Forwarded-For value becomes RemoteIp,
        // X-Forwarded-Proto value becomes Scheme.
        var result = await ApplyAsync(
            "127.0.0.1",
            "203.0.113.8",
            "https",
            new Dictionary<string, string?> { ["ForwardedHeaders:KnownProxies"] = "127.0.0.1" });

        Assert.Equal(IPAddress.Parse("203.0.113.8"), result.RemoteIp);
        Assert.Equal("https", result.Scheme);
    }

    [Fact]
    public async Task UntrustedDirectIpCannotSetForwardedHeaders()
    {
        // When KnownProxies is non-empty and the direct remote IP is not trusted,
        // X-Forwarded-For/X-Forwarded-Proto are NOT processed. Scheme defaults
        // to empty for DefaultHttpContext (not "http").
        var result = await ApplyAsync(
            "10.10.0.9",
            "203.0.113.8",
            "https",
            new Dictionary<string, string?> { ["ForwardedHeaders:KnownProxies"] = "127.0.0.1" });

        Assert.Equal(IPAddress.Parse("10.10.0.9"), result.RemoteIp);
        Assert.Equal(string.Empty, result.Scheme);
    }

    [Fact]
    public async Task MissingForwardedHeadersPreserveDirectConnectionValues()
    {
        // No X-Forwarded-* headers → RemoteIp stays as the direct connection IP,
        // Scheme stays as DefaultHttpContext's default (empty string in .NET 10).
        var result = await ApplyAsync(
            "127.0.0.1",
            null,
            null,
            new Dictionary<string, string?> { ["ForwardedHeaders:KnownProxies"] = "127.0.0.1" });

        Assert.Equal(IPAddress.Loopback, result.RemoteIp);
        Assert.Equal(string.Empty, result.Scheme);
    }

    [Fact]
    public async Task DirectApiAccessIgnoresForwardingWithoutConfiguredProxy()
    {
        // No KnownProxies configured → forwarded headers are NOT processed
        // (fail-closed). Direct connection IP and scheme are preserved.
        var result = await ApplyAsync(
            "198.51.100.4",
            "203.0.113.8",
            "https",
            new Dictionary<string, string?>());

        Assert.Equal(IPAddress.Parse("198.51.100.4"), result.RemoteIp);
        Assert.Equal(string.Empty, result.Scheme);
    }

    [Fact]
    public async Task NoTrustedProxiesForwardedHeadersAreNone()
    {
        // When no proxies or networks are configured, ForwardedHeaders must be
        // None so UseForwardedHeaders is a no-op even if called.
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>())
            .Build();
        var options = new ForwardedHeadersOptions();
        ForwardedHeadersConfiguration.Configure(options, configuration);

        Assert.Equal(ForwardedHeaders.None, options.ForwardedHeaders);
    }

    [Fact]
    public async Task ForwardingChainRespectsForwardLimit()
    {
        // Direct IP is trusted (127.0.0.1 in KnownProxies), so X-Forwarded-For
        // is processed. ForwardLimit limits forwarding-chain traversal.
        var limited = await ApplyAsync(
            "127.0.0.1",
            "203.0.113.8, 10.0.0.1",
            "https",
            new Dictionary<string, string?>
            {
                ["ForwardedHeaders:KnownProxies"] = "127.0.0.1, 10.0.0.1",
                ["ForwardedHeaders:ForwardLimit"] = "1",
            });

        Assert.Equal(IPAddress.Parse("10.0.0.1"), limited.RemoteIp);
        Assert.Equal("https", limited.Scheme);
    }

    [Fact]
    public async Task InvalidProxyConfigurationThrows()
    {
        // Invalid IP in KnownProxies must fail fast rather than silently trust.
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ForwardedHeaders:KnownProxies"] = "not-an-ip"
            })
            .Build();
        var options = new ForwardedHeadersOptions();

        Assert.Throws<InvalidOperationException>(() =>
            ForwardedHeadersConfiguration.Configure(options, configuration));
    }

    [Fact]
    public async Task InvalidNetworkConfigurationThrows()
    {
        // Invalid CIDR in KnownNetworks must fail fast.
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ForwardedHeaders:KnownNetworks"] = "not-a-cidr"
            })
            .Build();
        var options = new ForwardedHeadersOptions();

        Assert.Throws<InvalidOperationException>(() =>
            ForwardedHeadersConfiguration.Configure(options, configuration));
    }

    [Fact]
    public async Task ForwardLimitOutsideValidRangeThrows()
    {
        // ForwardLimit must be between 1 and 10.
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ForwardedHeaders:ForwardLimit"] = "0"
            })
            .Build();
        var options = new ForwardedHeadersOptions();

        Assert.Throws<InvalidOperationException>(() =>
            ForwardedHeadersConfiguration.Configure(options, configuration));
    }

    private static async Task<(IPAddress? RemoteIp, string Scheme)> ApplyAsync(
        string remoteIp,
        string? forwardedFor,
        string? forwardedProto,
        Dictionary<string, string?> settings)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        var options = new ForwardedHeadersOptions();
        ForwardedHeadersConfiguration.Configure(options, configuration);
        var app = new ApplicationBuilder(new ServiceCollection().AddLogging().BuildServiceProvider());
        (IPAddress? RemoteIp, string Scheme) result = default;
        app.UseForwardedHeaders(options);
        app.Run(context =>
        {
            result = (context.Connection.RemoteIpAddress, context.Request.Scheme);
            return Task.CompletedTask;
        });
        var pipeline = app.Build();
        var httpContext = new DefaultHttpContext();
        httpContext.Connection.RemoteIpAddress = IPAddress.Parse(remoteIp);
        if (forwardedFor is not null) httpContext.Request.Headers["X-Forwarded-For"] = forwardedFor;
        if (forwardedProto is not null) httpContext.Request.Headers["X-Forwarded-Proto"] = forwardedProto;

        await pipeline(httpContext);
        return result;
    }
}
