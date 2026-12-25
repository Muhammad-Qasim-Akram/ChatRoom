using System.Net;
using System.Net.Http.Json;
using Xunit;

namespace ChatRoom.Tests;

public class HealthTests
{
    [Fact]
    public async Task Liveness_ReturnsHealthy()
    {
        using var factory = new CustomWebApplicationFactory();
        factory.EnsureDb();
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/health/live");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.Contains("Healthy", body);
        Assert.DoesNotContain("ConnectionStrings", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Password", body, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Readiness_ReturnsStatusWithoutSecrets()
    {
        using var factory = new CustomWebApplicationFactory();
        factory.EnsureDb();
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/health/ready");

        Assert.True(response.StatusCode == HttpStatusCode.OK || response.StatusCode == HttpStatusCode.ServiceUnavailable);
        var body = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain("ConnectionStrings", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Password", body, StringComparison.OrdinalIgnoreCase);
    }
}
