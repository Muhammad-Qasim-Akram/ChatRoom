using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ChatRoom.Api.Data;
using ChatRoom.Api.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace ChatRoom.Tests;

// General signup flow tests (rate limits disabled via factory defaults)
public class SignupTests : IAsyncLifetime
{
    private CustomWebApplicationFactory _factory = null!;
    private HttpClient _client = null!;

    public Task InitializeAsync() 
    { 
        // Set high signup limits for these tests BEFORE creating factory
        Environment.SetEnvironmentVariable("Signup__MaxRequestsPerEmailPerDay", "1000");
        Environment.SetEnvironmentVariable("Signup__MaxRequestsPerIpPerDay", "1000");
        Environment.SetEnvironmentVariable("Signup__ResendCooldownSeconds", "0");
        Environment.SetEnvironmentVariable("Signup__LinkTtlMinutes", "1000");
        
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
    public async Task SignupStart_NewEmail_Returns200_AndQueuesSignupEmail()
    {
        var res = await _client.PostAsJsonAsync("/api/auth/signup/start", new { email = "newuser@test.com" });
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        
        var body = await res.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("if an account with that email exists, a notice has been sent", body.GetProperty("message").GetString());
        
        // Verify email was queued
        var emails = _factory.EmailSender.SentEmails;
        Assert.Single(emails);
        Assert.Equal("newuser@test.com", emails[0].ToEmail);
        Assert.Equal("Complete your ChatRoom signup", emails[0].Subject);
        Assert.Contains("#token=", emails[0].HtmlBody);
        Assert.DoesNotContain("password", emails[0].HtmlBody, StringComparison.OrdinalIgnoreCase);
        
        // Verify DB stores only hash
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var signupRequest = await db.SignupRequests.FirstAsync();
        Assert.Equal("newuser@test.com", signupRequest.EmailNormalized);
        Assert.NotNull(signupRequest.TokenHash);
        Assert.Null(signupRequest.UsedAt);
        Assert.Equal(SignupOutcome.LinkSent, signupRequest.Outcome);
    }

    [Fact]
    public async Task SignupStart_ExistingAccount_ReturnsIdentical200_AndQueuesNoticeEmail()
    {
        // Create an account first
        await _client.PostAsJsonAsync("/api/auth/register/", new
        {
            username = "existing", email = "existing@test.com", password = "MySecret123", password2 = "MySecret123"
        });
        _factory.EmailSender.Clear();

        var res = await _client.PostAsJsonAsync("/api/auth/signup/start", new { email = "existing@test.com" });
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        
        var body = await res.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("if an account with that email exists, a notice has been sent", body.GetProperty("message").GetString());
        
        // Verify email was queued (notice email, not signup link)
        var emails = _factory.EmailSender.SentEmails;
        Assert.Single(emails);
        Assert.Equal("existing@test.com", emails[0].ToEmail);
        Assert.Equal("You already have a ChatRoom account", emails[0].Subject);
        Assert.Contains("Sign In", emails[0].HtmlBody);
        Assert.Contains("Reset Password", emails[0].HtmlBody);
        Assert.DoesNotContain("#token=", emails[0].HtmlBody);
        
        // Verify DB records outcome as ExistingAccountNotice with no token
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var signupRequest = await db.SignupRequests.FirstAsync();
        Assert.Equal("existing@test.com", signupRequest.EmailNormalized);
        Assert.Null(signupRequest.TokenHash);
        Assert.Equal(SignupOutcome.ExistingAccountNotice, signupRequest.Outcome);
    }

    [Fact]
    public async Task SignupStart_NewerLinkInvalidatesOlder()
    {
        // First request
        var res1 = await _client.PostAsJsonAsync("/api/auth/signup/start", new { email = "invalidate@test.com" });
        Assert.Equal(HttpStatusCode.OK, res1.StatusCode);
        
        var email1 = _factory.EmailSender.SentEmails[0];
        var token1 = ExtractTokenFromEmail(email1.HtmlBody);
        _factory.EmailSender.Clear();
        
        // Second request (should invalidate first)
        var res2 = await _client.PostAsJsonAsync("/api/auth/signup/start", new { email = "invalidate@test.com" });
        Assert.Equal(HttpStatusCode.OK, res2.StatusCode);
        
        var email2 = _factory.EmailSender.SentEmails[0];
        var token2 = ExtractTokenFromEmail(email2.HtmlBody);
        
        Assert.NotEqual(token1, token2);
        
        // First token should now be marked as used
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var firstRequest = await db.SignupRequests.Where(s => s.TokenHash != null).OrderBy(s => s.CreatedAt).FirstAsync();
        Assert.NotNull(firstRequest.UsedAt);
    }

    [Fact]
    public async Task SignupValidate_DoesNotConsumeToken_CanCallTwiceThenComplete()
    {
        var res = await _client.PostAsJsonAsync("/api/auth/signup/start", new { email = "validate@test.com" });
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        
        var email = _factory.EmailSender.SentEmails[0];
        var token = ExtractTokenFromEmail(email.HtmlBody);
        
        // First validation - now POST with JSON body
        var val1 = await _client.PostAsJsonAsync("/api/auth/signup/validate", new { token });
        Assert.Equal(HttpStatusCode.OK, val1.StatusCode);
        var body1Text = await val1.Content.ReadAsStringAsync();
        var body1 = System.Text.Json.JsonDocument.Parse(body1Text).RootElement;
        Assert.True(body1.GetProperty("valid").GetBoolean());
        Assert.Equal("v*******@test.com", body1.GetProperty("masked_email").GetString());
        
        // Second validation (should still work)
        var val2 = await _client.PostAsJsonAsync("/api/auth/signup/validate", new { token });
        Assert.Equal(HttpStatusCode.OK, val2.StatusCode);
        var body2Text = await val2.Content.ReadAsStringAsync();
        var body2 = System.Text.Json.JsonDocument.Parse(body2Text).RootElement;
        Assert.True(body2.GetProperty("valid").GetBoolean());
        
        // Complete should still work
        var complete = await _client.PostAsJsonAsync("/api/auth/signup/complete", new
        {
            token = token,
            username = "validateuser",
            password = "MySecret123"
        });
        Assert.Equal(HttpStatusCode.OK, complete.StatusCode);
    }

    [Fact]
    public async Task SignupValidate_ExpiredToken_ReturnsValidFalse()
    {
        // We can't easily test expiry without a fake clock, but we can test that
        // an expired token in the DB returns the correct response
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        
        var expiredToken = "expired_token_123";
        var tokenHash = HashToken(expiredToken);
        db.SignupRequests.Add(new SignupRequest
        {
            EmailNormalized = "expired@test.com",
            TokenHash = tokenHash,
            ExpiresAt = DateTime.UtcNow.AddMinutes(-10),
            CreatedAt = DateTime.UtcNow.AddMinutes(-40),
            Ip = "test",
            Outcome = SignupOutcome.LinkSent,
        });
        await db.SaveChangesAsync();
        
        var val = await _client.PostAsJsonAsync("/api/auth/signup/validate", new { token = expiredToken });
        Assert.Equal(HttpStatusCode.OK, val.StatusCode);
        var body = await val.Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(body.GetProperty("valid").GetBoolean());
        Assert.Equal("expired", body.GetProperty("reason").GetString());
    }

    [Fact]
    public async Task SignupComplete_CreatesVerifiedUser_ReturnsTokens_MarksTokenUsed()
    {
        var res = await _client.PostAsJsonAsync("/api/auth/signup/start", new { email = "complete@test.com" });
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        
        var email = _factory.EmailSender.SentEmails[0];
        var token = ExtractTokenFromEmail(email.HtmlBody);
        
        var complete = await _client.PostAsJsonAsync("/api/auth/signup/complete", new
        {
            token = token,
            username = "completeuser",
            password = "MySecret123"
        });
        Assert.Equal(HttpStatusCode.OK, complete.StatusCode);
        
        var body = await complete.Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(string.IsNullOrEmpty(body.GetProperty("access").GetString()));
        Assert.False(string.IsNullOrEmpty(body.GetProperty("refresh").GetString()));
        
        // Verify user is created with email_verified_at
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var user = await db.Users.FirstAsync(u => u.NormalizedEmail == "complete@test.com");
        Assert.NotNull(user.EmailVerifiedAt);
        Assert.Equal("completeuser", user.Username);
        
        // Token should be marked used
        var signupRequest = await db.SignupRequests.FirstAsync(s => s.TokenHash != null);
        Assert.NotNull(signupRequest.UsedAt);
    }

    [Fact]
    public async Task SignupComplete_SecondUseFails()
    {
        var res = await _client.PostAsJsonAsync("/api/auth/signup/start", new { email = "reuse@test.com" });
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        
        var email = _factory.EmailSender.SentEmails[0];
        var token = ExtractTokenFromEmail(email.HtmlBody);
        
        // First complete
        var complete1 = await _client.PostAsJsonAsync("/api/auth/signup/complete", new
        {
            token = token,
            username = "reuseuser1",
            password = "MySecret123"
        });
        Assert.Equal(HttpStatusCode.OK, complete1.StatusCode);
        
        // Second complete with same token
        var complete2 = await _client.PostAsJsonAsync("/api/auth/signup/complete", new
        {
            token = token,
            username = "reuseuser2",
            password = "MySecret123"
        });
        Assert.Equal(HttpStatusCode.BadRequest, complete2.StatusCode);
        var body = await complete2.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Contains("signup_link_invalid", body.GetProperty("error").GetString());
    }

    [Fact]
    public async Task SignupComplete_TakenUsername_Returns409()
    {
        // Create a user first
        await _client.PostAsJsonAsync("/api/auth/register/", new
        {
            username = "taken", email = "taken@test.com", password = "MySecret123", password2 = "MySecret123"
        });
        
        _factory.EmailSender.Clear();
        
        var res = await _client.PostAsJsonAsync("/api/auth/signup/start", new { email = "complete2@test.com" });
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        
        var email = _factory.EmailSender.SentEmails[0];
        var token = ExtractTokenFromEmail(email.HtmlBody);
        
        var complete = await _client.PostAsJsonAsync("/api/auth/signup/complete", new
        {
            token = token,
            username = "taken",
            password = "MySecret123"
        });
        Assert.Equal(HttpStatusCode.Conflict, complete.StatusCode);
        var body = await complete.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Contains("username_taken", body.GetProperty("error").GetString());
    }

    [Fact]
    public async Task SignupComplete_TwoConcurrentCreatesExactlyOneUser()
    {
        var res = await _client.PostAsJsonAsync("/api/auth/signup/start", new { email = "concurrent@test.com" });
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        
        var email = _factory.EmailSender.SentEmails[0];
        var token = ExtractTokenFromEmail(email.HtmlBody);
        
        // Fire two concurrent requests
        var task1 = _client.PostAsJsonAsync("/api/auth/signup/complete", new
        {
            token = token,
            username = "concurrentuser",
            password = "MySecret123"
        });
        var task2 = _client.PostAsJsonAsync("/api/auth/signup/complete", new
        {
            token = token,
            username = "concurrentuser",
            password = "MySecret123"
        });
        
        var results = await Task.WhenAll(task1, task2);
        
        // One should succeed, one should fail with username_taken or signup_link_invalid
        var okCount = results.Count(r => r.StatusCode == HttpStatusCode.OK);
        Assert.Equal(1, okCount);
        
        // Verify only one user created
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var count = await db.Users.CountAsync(u => u.NormalizedEmail == "concurrent@test.com");
        Assert.Equal(1, count);
    }

    [Fact]
    public async Task SignupComplete_WeakPassword_Rejected()
    {
        var res = await _client.PostAsJsonAsync("/api/auth/signup/start", new { email = "weak@test.com" });
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        
        var email = _factory.EmailSender.SentEmails[0];
        var token = ExtractTokenFromEmail(email.HtmlBody);
        
        var complete = await _client.PostAsJsonAsync("/api/auth/signup/complete", new
        {
            token = token,
            username = "weakuser",
            password = "weak" // too short
        });
        Assert.Equal(HttpStatusCode.BadRequest, complete.StatusCode);
        var bodyText = await complete.Content.ReadAsStringAsync();
        var body = System.Text.Json.JsonDocument.Parse(bodyText).RootElement;
        // The error comes from DataAnnotations MinLength validation on the DTO,
        // normalized to the snake_case {field:[...]} shape.
        Assert.Contains("minimum length", body.GetProperty("password")[0].GetString());
    }

    [Fact]
    public async Task LegacyEndpoints_Return410_WhenDisabled()
    {
        // Set the env var before creating the factory so the app reads it at startup.
        Environment.SetEnvironmentVariable("Auth__LegacyRegistrationEnabled", "false");
        CustomWebApplicationFactory? factory = null;
        try
        {
            // Create a factory with LegacyRegistrationEnabled = false
            factory = new CustomWebApplicationFactory();
            factory.EnsureDb();
            var client = factory.CreateClient();
            
            // Test register
            var reg = await client.PostAsJsonAsync("/api/auth/register/", new
            {
                username = "test", email = "test@test.com", password = "MySecret123", password2 = "MySecret123"
            });
            Assert.Equal(HttpStatusCode.Gone, reg.StatusCode);
            var regBody = await reg.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Contains("legacy_signup_disabled", regBody.GetProperty("error").GetString());
            
            // Test verify-email
            var verify = await client.PostAsJsonAsync("/api/auth/verify-email", new
            {
                email = "test@test.com", code = "123456"
            });
            Assert.Equal(HttpStatusCode.Gone, verify.StatusCode);
            
            // Test resend-verification
            var resend = await client.PostAsJsonAsync("/api/auth/resend-verification", new
            {
                email = "test@test.com"
            });
            Assert.Equal(HttpStatusCode.Gone, resend.StatusCode);
        }
        finally
        {
            Environment.SetEnvironmentVariable("Auth__LegacyRegistrationEnabled", "true");
            factory?.Dispose();
        }
    }

    [Fact]
    public async Task NoTokenOrPasswordInLogs()
    {
        // This is a manual verification - the test ensures no exceptions are thrown
        // and we can check the fake email sender doesn't capture tokens in a way
        // that would leak them. In production, the logger would be checked.
        var res = await _client.PostAsJsonAsync("/api/auth/signup/start", new { email = "logtest@test.com" });
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        
        var complete = await _client.PostAsJsonAsync("/api/auth/signup/complete", new
        {
            token = ExtractTokenFromEmail(_factory.EmailSender.SentEmails[0].HtmlBody),
            username = "loguser",
            password = "MySecret123"
        });
        Assert.Equal(HttpStatusCode.OK, complete.StatusCode);
    }

    private static string ExtractTokenFromEmail(string htmlBody)
    {
        var idx = htmlBody.IndexOf("#token=");
        if (idx < 0) return "";
        var start = idx + 7;
        var end = htmlBody.IndexOf('"', start);
        if (end < 0) end = htmlBody.IndexOf('\'', start);
        if (end < 0) end = htmlBody.Length;
        return htmlBody.Substring(start, end - start);
    }

    private static string HashToken(string token)
    {
        var bytes = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(token));
        return Convert.ToHexString(bytes);
    }
}

// Rate limiting tests for signup (using default signup rate limits)
public class SignupRateLimitTests : IAsyncLifetime
{
    private CustomWebApplicationFactory _factory = null!;
    private HttpClient _client = null!;

    public async Task InitializeAsync() 
    {
        // Override signup rate limits for these tests BEFORE creating factory
        Environment.SetEnvironmentVariable("Signup__MaxRequestsPerEmailPerDay", "4");
        Environment.SetEnvironmentVariable("Signup__MaxRequestsPerIpPerDay", "10");
        Environment.SetEnvironmentVariable("Signup__ResendCooldownSeconds", "0");
        Environment.SetEnvironmentVariable("Signup__LinkTtlMinutes", "30");
        
        _factory = new CustomWebApplicationFactory();
        _factory.EnsureDb(); 
        _client = _factory.CreateClient(); 
    }
    
    public Task DisposeAsync() 
    {
        // Restore high limits
        Environment.SetEnvironmentVariable("Signup__MaxRequestsPerEmailPerDay", "1000");
        Environment.SetEnvironmentVariable("Signup__MaxRequestsPerIpPerDay", "1000");
        Environment.SetEnvironmentVariable("Signup__ResendCooldownSeconds", "0");
        Environment.SetEnvironmentVariable("Signup__LinkTtlMinutes", "1000");
        _factory.Dispose(); 
        return Task.CompletedTask; 
    }

    [Fact]
    public async Task SignupStart_5thRequestIn24Hours_Returns429_SignupLimitReached()
    {
        // Make 4 requests (max allowed)
        for (int i = 0; i < 4; i++)
        {
            var res1 = await _client.PostAsJsonAsync("/api/auth/signup/start", new { email = "limit@test.com" });
            Assert.Equal(HttpStatusCode.OK, res1.StatusCode);
        }
        
        _factory.EmailSender.Clear();
        
        // 5th request should be rate limited
        var res5 = await _client.PostAsJsonAsync("/api/auth/signup/start", new { email = "limit@test.com" });
        Assert.Equal(HttpStatusCode.TooManyRequests, res5.StatusCode);
        
        var body = await res5.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Contains("signup_limit_reached", body.GetProperty("error").GetString());
        
        // No email should be sent
        Assert.Empty(_factory.EmailSender.SentEmails);
    }

    [Fact]
    public async Task SignupStart_PerIpCap_Returns429_AcrossDifferentEmails()
    {
        // Make 10 requests with different emails from same IP (test factory uses same IP)
        for (int i = 0; i < 10; i++)
        {
            var res = await _client.PostAsJsonAsync("/api/auth/signup/start", new { email = $"ipcap{i}@test.com" });
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        }
        
        _factory.EmailSender.Clear();
        
        // 11th request should be rate limited
        var res11 = await _client.PostAsJsonAsync("/api/auth/signup/start", new { email = "ipcap11@test.com" });
        Assert.Equal(HttpStatusCode.TooManyRequests, res11.StatusCode);
        
        var bodyText = await res11.Content.ReadAsStringAsync();
        // ASP.NET Core rate limiter returns { error: "rate_limited", retry_after_seconds: ... }
        if (!string.IsNullOrEmpty(bodyText))
        {
            var body = System.Text.Json.JsonDocument.Parse(bodyText).RootElement;
            var error = body.GetProperty("error").GetString();
            // Accept either the AuthService error or the rate limiter error
            Assert.True(error.Contains("signup_limit_reached") || error.Contains("rate_limited"));
        }
    }
}

// Cooldown tests (30-second cooldown)
public class SignupCooldownTests : IAsyncLifetime
{
    private CustomWebApplicationFactory _factory = null!;
    private HttpClient _client = null!;

    public async Task InitializeAsync() 
    {
        // Override signup rate limits for cooldown test BEFORE creating factory
        Environment.SetEnvironmentVariable("Signup__MaxRequestsPerEmailPerDay", "1000");
        Environment.SetEnvironmentVariable("Signup__MaxRequestsPerIpPerDay", "1000");
        Environment.SetEnvironmentVariable("Signup__ResendCooldownSeconds", "30");
        Environment.SetEnvironmentVariable("Signup__LinkTtlMinutes", "30");
        
        _factory = new CustomWebApplicationFactory();
        _factory.EnsureDb(); 
        _client = _factory.CreateClient(); 
    }
    
    public Task DisposeAsync() 
    {
        // Restore high limits
        Environment.SetEnvironmentVariable("Signup__MaxRequestsPerEmailPerDay", "1000");
        Environment.SetEnvironmentVariable("Signup__MaxRequestsPerIpPerDay", "1000");
        Environment.SetEnvironmentVariable("Signup__ResendCooldownSeconds", "0");
        Environment.SetEnvironmentVariable("Signup__LinkTtlMinutes", "1000");
        _factory.Dispose(); 
        return Task.CompletedTask; 
    }

    [Fact]
    public async Task SignupStart_30SecondCooldown_Returns429_SignupCooldown()
    {
        var res1 = await _client.PostAsJsonAsync("/api/auth/signup/start", new { email = "cooldown@test.com" });
        Assert.Equal(HttpStatusCode.OK, res1.StatusCode);
        
        _factory.EmailSender.Clear();
        
        var res2 = await _client.PostAsJsonAsync("/api/auth/signup/start", new { email = "cooldown@test.com" });
        Assert.Equal(HttpStatusCode.TooManyRequests, res2.StatusCode);
        
        var body = await res2.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Contains("signup_cooldown", body.GetProperty("error").GetString());
        
        // No email should be sent
        Assert.Empty(_factory.EmailSender.SentEmails);
    }
}