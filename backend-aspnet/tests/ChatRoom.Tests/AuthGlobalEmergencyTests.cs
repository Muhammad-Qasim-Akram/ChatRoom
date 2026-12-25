using System.Net;
using System.Net.Http.Json;
using Xunit;

namespace ChatRoom.Tests;

public class AuthGlobalEmergencyTests : IAsyncLifetime
{
    private CustomWebApplicationFactory _factory = null!;
    private HttpClient _client = null!;

    public async Task InitializeAsync()
    {
        // High per-IP limits so global limit is the binding constraint
        Environment.SetEnvironmentVariable("Auth__Login__PermitLimit", "1000");
        Environment.SetEnvironmentVariable("Auth__Login__WindowSeconds", "60");
        Environment.SetEnvironmentVariable("Auth__GlobalEmergencyPermitLimit", "5");
        Environment.SetEnvironmentVariable("Auth__GlobalEmergencyWindowSeconds", "60");
        Environment.SetEnvironmentVariable("ForwardedHeaders__KnownProxies", "127.0.0.1");

        _factory = new CustomWebApplicationFactory();
        _factory.EnsureDb();
        _client = _factory.CreateClient();
    }

    public Task DisposeAsync()
    {
        Environment.SetEnvironmentVariable("Auth__Login__PermitLimit", null);
        Environment.SetEnvironmentVariable("Auth__Login__WindowSeconds", null);
        Environment.SetEnvironmentVariable("Auth__GlobalEmergencyPermitLimit", null);
        Environment.SetEnvironmentVariable("Auth__GlobalEmergencyWindowSeconds", null);
        Environment.SetEnvironmentVariable("ForwardedHeaders__KnownProxies", null);
        _factory.Dispose();
        return Task.CompletedTask;
    }

    [Fact]
    public async Task GlobalEmergency_LimitsTotalAcrossRequests()
    {
        int successCount = 0;
        for (int i = 0; i < 10; i++)
        {
            var req = new HttpRequestMessage(HttpMethod.Post, "/api/auth/login/");
            req.Content = JsonContent.Create(new { username = "nobody", password = "wrong" });
            req.Headers.TryAddWithoutValidation("X-Forwarded-For", $"192.0.2.{100 + i}");
            var res = await _client.SendAsync(req);
            if (res.StatusCode == HttpStatusCode.TooManyRequests)
                break;
            successCount++;
        }

        Assert.True(successCount <= 5, $"Expected at most 5 global successes, got {successCount}");
    }
}
