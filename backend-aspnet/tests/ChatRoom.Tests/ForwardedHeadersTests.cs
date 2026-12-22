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
        var result = await ApplyAsync(
            "127.0.0.1",
            "203.0.113.8",
            "https",
            new Dictionary<string, string?> { ["ForwardedHeaders:KnownProxies"] = "127.0.0.1" });

        Assert.Equal(IPAddress.Parse("203.0.113.8"), result.RemoteIp);
        Assert.Equal("https", result.Scheme);
    }

    [Fact]
    public async Task UntrustedSourceCannotSetForwardedHeaders()
    {
        var result = await ApplyAsync(
            "10.10.0.9",
            "203.0.113.8",
            "https",
            new Dictionary<string, string?> { ["ForwardedHeaders:KnownProxies"] = "127.0.0.1" });

        Assert.Equal(IPAddress.Parse("10.10.0.9"), result.RemoteIp);
        Assert.Equal("http", result.Scheme);
    }

    [Fact]
    public async Task MissingForwardedHeadersPreserveDirectConnectionValues()
    {
        var result = await ApplyAsync(
            "127.0.0.1",
            null,
            null,
            new Dictionary<string, string?> { ["ForwardedHeaders:KnownProxies"] = "127.0.0.1" });

        Assert.Equal(IPAddress.Loopback, result.RemoteIp);
        Assert.Equal("http", result.Scheme);
    }

    [Fact]
    public async Task DirectApiAccessIgnoresForwardingWithoutConfiguredProxy()
    {
        var result = await ApplyAsync(
            "198.51.100.4",
            "203.0.113.8",
            "https",
            new Dictionary<string, string?>());

        Assert.Equal(IPAddress.Parse("198.51.100.4"), result.RemoteIp);
        Assert.Equal("http", result.Scheme);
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
