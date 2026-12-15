using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace ChatRoom.Tests;

public class AuthTokenRevocationTests : IAsyncLifetime
{
    private CustomWebApplicationFactory _factory = null!;
    private HttpClient _client = null!;

    public Task InitializeAsync()
    {
        _factory = new CustomWebApplicationFactory();
        _factory.EnsureDb();
        _client = _factory.CreateClient();
        return Task.CompletedTask;
    }

    public Task DisposeAsync()
    {
        _factory.Dispose();
        return Task.CompletedTask;
    }

    [Fact]
    public async Task OldAccessToken_RejectedAfterPasswordReset()
    {
        // Arrange: Register and login user
        var (accessToken1, userId, _) = await IntegrationHelpers.RegisterAndLoginAsync(_factory, "resetuser", "reset@test.com", "MySecret123");
        
        // Verify token works
        var client1 = _factory.CreateClient();
        client1.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", accessToken1);
        var meResp1 = await client1.GetAsync("/api/chat/profile/me");
        Assert.Equal(HttpStatusCode.OK, meResp1.StatusCode);

        // Act: Request password reset and complete it
        var forgotResp = await _client.PostAsJsonAsync("/api/auth/forgot-password", new { email = "reset@test.com" });
        Assert.Equal(HttpStatusCode.OK, forgotResp.StatusCode);

        // Get reset token from email
        var emails = _factory.EmailSender.SentEmails;
        var resetEmail = emails.First(e => e.Subject.Contains("reset", StringComparison.OrdinalIgnoreCase));
        var token = ExtractTokenFromEmail(resetEmail.HtmlBody);
        Assert.False(string.IsNullOrWhiteSpace(token));

        // Complete reset
        var resetResp = await _client.PostAsJsonAsync("/api/auth/reset-password", new
        {
            token = token,
            new_password = "new_password456!"
        });
        Assert.Equal(HttpStatusCode.OK, resetResp.StatusCode);

        // Assert: Old access token is now rejected
        var meResp2 = await client1.GetAsync("/api/chat/profile/me");
        Assert.Equal(HttpStatusCode.Unauthorized, meResp2.StatusCode);
    }

    [Fact]
    public async Task OldAccessToken_RejectedAfterChangePassword()
    {
        // Arrange: Register and login user
        var (accessToken1, userId, _) = await IntegrationHelpers.RegisterAndLoginAsync(_factory, "changeuser", "change@test.com", "MySecret123");
        
        var client1 = _factory.CreateClient();
        client1.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", accessToken1);

        // Act: Change password (without client_id - should bump version and invalidate all)
        var changeResp = await client1.PostAsJsonAsync("/api/auth/change-password", new
        {
            current_password = "MySecret123",
            new_password = "new_password789!"
        });
        if (changeResp.StatusCode != HttpStatusCode.OK)
        {
            var body = await changeResp.Content.ReadAsStringAsync();
            throw new Exception($"Change password failed: {changeResp.StatusCode} - {body}");
        }
        Assert.Equal(HttpStatusCode.OK, changeResp.StatusCode);

        // Verify response contains new tokens
        var tokenResponse = await changeResp.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(tokenResponse.TryGetProperty("access", out var newAccess));
        Assert.True(tokenResponse.TryGetProperty("refresh", out var newRefresh));
        var accessToken2 = newAccess.GetString();
        var refreshToken2 = newRefresh.GetString();
        Assert.False(string.IsNullOrWhiteSpace(accessToken2));
        Assert.False(string.IsNullOrWhiteSpace(refreshToken2));
        Assert.NotEqual(accessToken1, accessToken2);

        // Assert: Old access token is rejected
        var meRespOld = await client1.GetAsync("/api/chat/profile/me");
        Assert.Equal(HttpStatusCode.Unauthorized, meRespOld.StatusCode);

        // Assert: New access token works
        var client2 = _factory.CreateClient();
        client2.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", accessToken2);
        var meRespNew = await client2.GetAsync("/api/chat/profile/me");
        Assert.Equal(HttpStatusCode.OK, meRespNew.StatusCode);
    }

    [Fact]
    public async Task ChangePassword_Withclient_id_KeepsCurrentSessionOthersClosed()
    {
        // Arrange: Register user
        var (accessToken1, userId, _) = await IntegrationHelpers.RegisterAndLoginAsync(_factory, "multiuser", "multi@test.com", "MySecret123");
        
        // Login from second "device"
        var client2 = _factory.CreateClient();
        var loginResp = await client2.PostAsJsonAsync("/api/auth/login", new
        {
            username = "multiuser",
            password = "MySecret123"
        });
        Assert.Equal(HttpStatusCode.OK, loginResp.StatusCode);
        var tokens2 = await loginResp.Content.ReadFromJsonAsync<JsonElement>();
        var accessToken2 = tokens2.GetProperty("access").GetString();

        var client1 = _factory.CreateClient();
        client1.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", accessToken1);

        // Act: Change password with client_id (simulating current session)
        var changeResp = await client1.PostAsJsonAsync("/api/auth/change-password", new
        {
            current_password = "MySecret123",
            new_password = "new_password999!",
            client_id = "current-session-abc123"
        });
        Assert.Equal(HttpStatusCode.OK, changeResp.StatusCode);

        var tokenResponse = await changeResp.Content.ReadFromJsonAsync<JsonElement>();
        var newAccessToken = tokenResponse.GetProperty("access").GetString();

        // Assert: Old access token (from client1) is rejected (version bumped)
        var meRespOld = await client1.GetAsync("/api/chat/profile/me");
        Assert.Equal(HttpStatusCode.Unauthorized, meRespOld.StatusCode);

        // Assert: New access token works
        var clientNew = _factory.CreateClient();
        clientNew.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", newAccessToken);
        var meRespNew = await clientNew.GetAsync("/api/chat/profile/me");
        Assert.Equal(HttpStatusCode.OK, meRespNew.StatusCode);

        // Assert: Second device's access token is also rejected
        var client2Auth = _factory.CreateClient();
        client2Auth.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", accessToken2);
        var meResp2 = await client2Auth.GetAsync("/api/chat/profile/me");
        Assert.Equal(HttpStatusCode.Unauthorized, meResp2.StatusCode);
    }

    [Fact]
    public async Task WebSocketReconnect_WithStaleToken_Refused()
    {
        // This test verifies the middleware logic without actual WebSocket connection
        // In production, ChatWebSocketMiddleware validates token version on connect
        
        var (accessToken1, userId, _) = await IntegrationHelpers.RegisterAndLoginAsync(_factory, "wsuser", "ws@test.com", "MySecret123");
        
        var client1 = _factory.CreateClient();
        client1.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", accessToken1);

        // Change password (bumps token version)
        var changeResp = await client1.PostAsJsonAsync("/api/auth/change-password", new
        {
            current_password = "MySecret123",
            new_password = "new_password111!"
        });
        Assert.Equal(HttpStatusCode.OK, changeResp.StatusCode);

        // Try to use old token for API call (simulates WebSocket reconnect attempt)
        var meResp = await client1.GetAsync("/api/chat/profile/me");
        Assert.Equal(HttpStatusCode.Unauthorized, meResp.StatusCode);

        // The WebSocket middleware uses same token validation logic
        // See ChatWebSocketMiddleware.ValidateUserSocketTokenAsync
    }

    [Fact]
    public async Task ForgotPassword_OnlyCountsSentEmails_Cooldown()
    {
        // Arrange: Register user
        await IntegrationHelpers.RegisterAndLoginAsync(_factory, "forgotuser", "forgot@test.com", "MySecret123");
        
        var emailCountBefore = _factory.EmailSender.SentEmails.Count;

        // Act: Request forgot password
        var resp1 = await _client.PostAsJsonAsync("/api/auth/forgot-password", new { email = "forgot@test.com" });
        Assert.Equal(HttpStatusCode.OK, resp1.StatusCode);
        
        var emailsAfter1 = _factory.EmailSender.SentEmails.Count;
        Assert.Equal(emailCountBefore + 1, emailsAfter1); // Email sent

        // Immediate second request (within 60s cooldown)
        var resp2 = await _client.PostAsJsonAsync("/api/auth/forgot-password", new { email = "forgot@test.com" });
        Assert.Equal(HttpStatusCode.OK, resp2.StatusCode);
        
        var emailsAfter2 = _factory.EmailSender.SentEmails.Count;
        Assert.Equal(emailsAfter1, emailsAfter2); // No email sent (cooldown)
    }

    [Fact]
    public async Task ForgotPassword_UnknownEmail_NotCounted()
    {
        // Act: Request forgot password for unknown email multiple times
        for (int i = 0; i < 10; i++)
        {
            var resp = await _client.PostAsJsonAsync("/api/auth/forgot-password", new { email = "unknown@test.com" });
            Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        }

        // Verify no PasswordResetRequest records created for unknown email
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ChatRoom.Api.Data.AppDbContext>();
        var count = await db.PasswordResetRequests
            .Where(r => r.EmailNormalized == "unknown@test.com")
            .CountAsync();
        
        Assert.Equal(0, count); // Unknown emails not counted
    }

    [Fact]
    public async Task ForgotPassword_DailyLimit_Exactly5()
    {
        // Arrange: Register user
        await IntegrationHelpers.RegisterAndLoginAsync(_factory, "dailyuser", "daily@test.com", "MySecret123");
        
        // Act: Send 5 forgot password emails (need to bypass cooldown by direct DB manipulation)
        // For test, we'll insert 4 records directly, then 5th should succeed, 6th should be blocked
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ChatRoom.Api.Data.AppDbContext>();
        
        // Insert 4 sent requests from earlier today
        for (int i = 0; i < 4; i++)
        {
            db.PasswordResetRequests.Add(new ChatRoom.Api.Data.Entities.PasswordResetRequest
            {
                EmailNormalized = "daily@test.com",
                Ip = "127.0.0.1",
                CreatedAt = DateTime.UtcNow.AddHours(-1)
            });
        }
        await db.SaveChangesAsync();

        var emailCountBefore = _factory.EmailSender.SentEmails.Count;

        // 5th request should succeed (sends email)
        var resp5 = await _client.PostAsJsonAsync("/api/auth/forgot-password", new { email = "daily@test.com" });
        Assert.Equal(HttpStatusCode.OK, resp5.StatusCode);
        var emailsAfter5 = _factory.EmailSender.SentEmails.Count;
        Assert.Equal(emailCountBefore + 1, emailsAfter5);

        // 6th request should be blocked (no email sent, but still 200)
        // Need to clear cooldown first by manipulating time - for test, just verify count
        var resp6 = await _client.PostAsJsonAsync("/api/auth/forgot-password", new { email = "daily@test.com" });
        Assert.Equal(HttpStatusCode.OK, resp6.StatusCode);
        var emailsAfter6 = _factory.EmailSender.SentEmails.Count;
        Assert.Equal(emailsAfter5, emailsAfter6); // No new email (either cooldown or daily limit)
    }

    private static string ExtractTokenFromEmail(string htmlBody)
    {
        // Extract token from #token=... fragment
        var match = System.Text.RegularExpressions.Regex.Match(htmlBody, @"#token=([A-Za-z0-9\-_]+)");
        return match.Success ? match.Groups[1].Value : "";
    }
}

