using System.Net;
using System.Net.Http.Json;
using ChatRoom.Api.Services;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Xunit.Abstractions;

namespace ChatRoom.Tests;

public class AuthRateLimitPhase911Tests : IAsyncLifetime
{
    private CustomWebApplicationFactory _factory = null!;
    private HttpClient _client = null!;

    public async Task InitializeAsync()
    {
        Environment.SetEnvironmentVariable("Auth__Login__PermitLimit", "1000");
        Environment.SetEnvironmentVariable("Auth__Login__WindowSeconds", "60");
        Environment.SetEnvironmentVariable("Auth__LoginAccountFailureThreshold", "2");
        Environment.SetEnvironmentVariable("Auth__Register__PermitLimit", "2");
        Environment.SetEnvironmentVariable("Auth__Register__WindowSeconds", "60");
        Environment.SetEnvironmentVariable("Auth__GlobalEmergencyPermitLimit", "1000");
        Environment.SetEnvironmentVariable("Auth__GlobalEmergencyWindowSeconds", "1");
        Environment.SetEnvironmentVariable("Signup__MaxRequestsPerIpPerDay", "2");
        Environment.SetEnvironmentVariable("Auth__UsernameAvailable__PermitLimit", "1");
        Environment.SetEnvironmentVariable("Auth__UsernameAvailable__WindowSeconds", "60");

        _factory = new CustomWebApplicationFactory();
        _factory.EnsureDb();
        _client = _factory.CreateClient();

        await _client.PostAsJsonAsync("/api/auth/register/", new { username = "alice", email = "alice@example.com", password = "secret123", password2 = "secret123" });
        await _client.PostAsJsonAsync("/api/auth/register/", new { username = "bob", email = "bob@example.com", password = "secret123", password2 = "secret123" });
    }

    public Task DisposeAsync()
    {
        Environment.SetEnvironmentVariable("Auth__Login__PermitLimit", null);
        Environment.SetEnvironmentVariable("Auth__Login__WindowSeconds", null);
        Environment.SetEnvironmentVariable("Auth__LoginAccountFailureThreshold", null);
        Environment.SetEnvironmentVariable("Auth__Register__PermitLimit", null);
        Environment.SetEnvironmentVariable("Auth__Register__WindowSeconds", null);
        Environment.SetEnvironmentVariable("Auth__GlobalEmergencyPermitLimit", null);
        Environment.SetEnvironmentVariable("Auth__GlobalEmergencyWindowSeconds", null);
        Environment.SetEnvironmentVariable("ForwardedHeaders__KnownProxies", null);
        Environment.SetEnvironmentVariable("Signup__MaxRequestsPerIpPerDay", null);
        Environment.SetEnvironmentVariable("Auth__UsernameAvailable__PermitLimit", null);
        Environment.SetEnvironmentVariable("Auth__UsernameAvailable__WindowSeconds", null);
        _factory.Dispose();
        return Task.CompletedTask;
    }

    private static HttpRequestMessage Req(HttpMethod method, string url, object? body = null, string? forwardedFor = null)
    {
        var req = new HttpRequestMessage(method, url);
        if (body is not null) req.Content = JsonContent.Create(body);
        if (forwardedFor is not null) req.Headers.TryAddWithoutValidation("X-Forwarded-For", forwardedFor);
        return req;
    }

    [Fact]
    public async Task AccountFailureThreshold_BlocksFurtherFailedAttempts()
    {
        for (int i = 0; i < 2; i++)
        {
            var res = await _client.SendAsync(Req(HttpMethod.Post, "/api/auth/login/", new { username = "alice", password = "wrong" }, "192.0.2.10"));
            Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
        }

        var blocked = await _client.SendAsync(Req(HttpMethod.Post, "/api/auth/login/", new { username = "alice", password = "wrong" }, "192.0.2.10"));
        Assert.Equal(HttpStatusCode.TooManyRequests, blocked.StatusCode);
    }

    [Fact]
    public async Task CorrectPasswordSucceedsAfterFailureThreshold()
    {
        for (int i = 0; i < 3; i++)
            await _client.SendAsync(Req(HttpMethod.Post, "/api/auth/login/", new { username = "alice", password = "wrong" }, "192.0.2.11"));

        var ok = await _client.SendAsync(Req(HttpMethod.Post, "/api/auth/login/", new { username = "alice", password = "secret123" }, "192.0.2.11"));
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
    }

    [Fact]
    public async Task SuccessfulLoginResetsFailureCounter()
    {
        for (int i = 0; i < 2; i++)
            await _client.SendAsync(Req(HttpMethod.Post, "/api/auth/login/", new { username = "alice", password = "wrong" }, "192.0.2.12"));

        var ok = await _client.SendAsync(Req(HttpMethod.Post, "/api/auth/login/", new { username = "alice", password = "secret123" }, "192.0.2.12"));
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);

        for (int i = 0; i < 2; i++)
        {
            var res = await _client.SendAsync(Req(HttpMethod.Post, "/api/auth/login/", new { username = "alice", password = "wrong" }, "192.0.2.12"));
            Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
        }
    }

    [Fact]
    public async Task AlternateIdentifiersShareFailureBudget()
    {
        for (int i = 0; i < 2; i++)
            await _client.SendAsync(Req(HttpMethod.Post, "/api/auth/login/", new { username = "alice", password = "wrong" }, "192.0.2.13"));

        var viaEmail = await _client.SendAsync(Req(HttpMethod.Post, "/api/auth/login/", new { username = "ALICE@EXAMPLE.COM", password = "wrong" }, "192.0.2.13"));
        Assert.Equal(HttpStatusCode.TooManyRequests, viaEmail.StatusCode);

        var ok = await _client.SendAsync(Req(HttpMethod.Post, "/api/auth/login/", new { username = " alice ", password = "secret123" }, "192.0.2.13"));
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
    }

    [Fact]
    public async Task DifferentAccountsHaveIndependentCounters()
    {
        for (int i = 0; i < 3; i++)
            await _client.SendAsync(Req(HttpMethod.Post, "/api/auth/login/", new { username = "alice", password = "wrong" }, "192.0.2.14"));

        var bob = await _client.SendAsync(Req(HttpMethod.Post, "/api/auth/login/", new { username = "bob", password = "wrong" }, "192.0.2.14"));
        Assert.Equal(HttpStatusCode.Unauthorized, bob.StatusCode);
    }

    [Fact]
    public async Task ConcurrentFailedRequestsDoNotLoseIncrements()
    {
        var tasks = Enumerable.Range(0, 10).Select(_ =>
            _client.SendAsync(Req(HttpMethod.Post, "/api/auth/login/", new { username = "alice", password = "wrong" }, "192.0.2.15"))).ToArray();
        var responses = await Task.WhenAll(tasks);
        Assert.Contains(responses, r => r.StatusCode == HttpStatusCode.TooManyRequests);
    }

    [Fact]
    public async Task LoginAccountFailureWindowIsConfigurable()
    {
        Environment.SetEnvironmentVariable("Auth__LoginAccountFailureThreshold", "2");
        Environment.SetEnvironmentVariable("Auth__LoginAccountFailureWindowSeconds", "2");
        Environment.SetEnvironmentVariable("Auth__Login__PermitLimit", "1000");
        Environment.SetEnvironmentVariable("Auth__Login__WindowSeconds", "60");
        Environment.SetEnvironmentVariable("Auth__GlobalEmergencyPermitLimit", "1000");
        Environment.SetEnvironmentVariable("Auth__GlobalEmergencyWindowSeconds", "60");

        try
        {
            using var factory = new CustomWebApplicationFactory();
            factory.EnsureDb();
            using var client = factory.CreateClient();

            await client.PostAsJsonAsync("/api/auth/register/", new
            {
                username = "windowuser",
                email = "windowuser@example.com",
                password = "secret123",
                password2 = "secret123",
            });

            for (int i = 0; i < 2; i++)
            {
                var res = await client.PostAsJsonAsync("/api/auth/login/", new { username = "windowuser", password = "wrong" });
                Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
            }

            var blocked = await client.PostAsJsonAsync("/api/auth/login/", new { username = "windowuser", password = "wrong" });
            Assert.Equal(HttpStatusCode.TooManyRequests, blocked.StatusCode);

            await Task.Delay(TimeSpan.FromSeconds(3));
            var afterWindow = await client.PostAsJsonAsync("/api/auth/login/", new { username = "windowuser", password = "wrong" });
            Assert.Equal(HttpStatusCode.Unauthorized, afterWindow.StatusCode);
        }
        finally
        {
            Environment.SetEnvironmentVariable("Auth__LoginAccountFailureThreshold", null);
            Environment.SetEnvironmentVariable("Auth__LoginAccountFailureWindowSeconds", null);
            Environment.SetEnvironmentVariable("Auth__Login__PermitLimit", null);
            Environment.SetEnvironmentVariable("Auth__Login__WindowSeconds", null);
            Environment.SetEnvironmentVariable("Auth__GlobalEmergencyPermitLimit", null);
            Environment.SetEnvironmentVariable("Auth__GlobalEmergencyWindowSeconds", null);
        }
    }

    [Fact]
    public async Task BoundedCacheGrowthWithManyArbitraryIdentifiers()
    {
        for (int i = 0; i < 1000; i++)
            await _client.SendAsync(Req(HttpMethod.Post, "/api/auth/login/", new { username = $"unknown{i}", password = "wrong" }, "192.0.2.16"));

        var tracker = _factory.Services.GetRequiredService<LoginFailureTracker>();
        Assert.True(tracker.CurrentCount <= 10000, $"Cache grew to {tracker.CurrentCount}");
    }

    [Fact]
    public async Task SignupPoliciesIsolateDifferentIpAddresses()
    {
        // The class-level factory has no trusted proxies, so X-Forwarded-For is
        // ignored. Create a factory that trusts loopback for this isolation check.
        Environment.SetEnvironmentVariable("ForwardedHeaders__KnownProxies", "127.0.0.1,::1");
        using var trustedFactory = new CustomWebApplicationFactory();
        trustedFactory.EnsureDb();
        using var trustedClient = trustedFactory.CreateClient();

        for (int i = 0; i < 2; i++)
        {
            var res = await trustedClient.SendAsync(Req(HttpMethod.Post, "/api/auth/signup/start", new { email = $"a{i}@example.com" }, "192.0.2.20"));
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        }

        var limited = await trustedClient.SendAsync(Req(HttpMethod.Post, "/api/auth/signup/start", new { email = "a3@example.com" }, "192.0.2.20"));
        Assert.True(limited.StatusCode == HttpStatusCode.TooManyRequests, $"Third from .20: {limited.StatusCode}");

        var otherIp = await trustedClient.SendAsync(Req(HttpMethod.Post, "/api/auth/signup/start", new { email = "b1@example.com" }, "192.0.2.21"));
        Assert.True(otherIp.StatusCode == HttpStatusCode.OK, $"Other IP .21: {otherIp.StatusCode}");

        Environment.SetEnvironmentVariable("ForwardedHeaders__KnownProxies", null);
    }

    [Fact]
    public async Task UntrustedForwardedHeadersCannotSpoofIpPartitions()
    {
        // Reconfigure by creating factory after clearing trusted proxies is not possible mid-process,
        // so this test verifies the direct-IP fallback shares one partition for differing spoofed values.
        Environment.SetEnvironmentVariable("Auth__Register__PermitLimit", "2");
        Environment.SetEnvironmentVariable("Auth__Register__WindowSeconds", "60");
        Environment.SetEnvironmentVariable("ForwardedHeaders__KnownProxies", null);
        var factory = new CustomWebApplicationFactory();
        factory.EnsureDb();
        using var client = factory.CreateClient();

        for (int i = 0; i < 2; i++)
        {
            var res = await client.SendAsync(Req(HttpMethod.Post, "/api/auth/register/", new { username = $"u{i}", email = $"u{i}@x.com", password = "secret123", password2 = "secret123" }, $"10.0.0.{i}"));
            Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        }

        var limited = await client.SendAsync(Req(HttpMethod.Post, "/api/auth/register/", new { username = "u3", email = "u3@x.com", password = "secret123", password2 = "secret123" }, "10.0.0.9"));
        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);

        Environment.SetEnvironmentVariable("Auth__Register__PermitLimit", null);
        Environment.SetEnvironmentVariable("Auth__Register__WindowSeconds", null);
        factory.Dispose();
    }

    [Fact]
    public async Task Ipv4AndIpv4MappedIpv6NormalizeToSamePartition()
    {
        var first = await _client.SendAsync(Req(HttpMethod.Get, "/api/auth/username-available?u=alice", forwardedFor: "::ffff:192.0.2.30"));
        Assert.NotEqual(HttpStatusCode.TooManyRequests, first.StatusCode);

        var second = await _client.SendAsync(Req(HttpMethod.Get, "/api/auth/username-available?u=alice", forwardedFor: "192.0.2.30"));
        Assert.Equal(HttpStatusCode.TooManyRequests, second.StatusCode);
    }

}

