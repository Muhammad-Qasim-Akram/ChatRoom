using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Xunit;

namespace ChatRoom.Tests;

public class AuthTests : IAsyncLifetime
{
    private readonly CustomWebApplicationFactory _factory = new();

    public Task InitializeAsync() { _factory.EnsureDb(); return Task.CompletedTask; }
    public Task DisposeAsync() { _factory.Dispose(); return Task.CompletedTask; }

    [Fact]
    public async Task Register_Returns_201_With_UserSerializer_Shape()
    {
        var client = _factory.CreateClient();
        var res = await client.PostAsJsonAsync("/api/auth/register/", new
        {
            username = "alice", email = "a@x.com", password = "MySecret123", password2 = "MySecret123",
        });

        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        var body = await res.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(body.TryGetProperty("id", out _));
        Assert.Equal("alice", body.GetProperty("username").GetString());
        Assert.Equal("a@x.com", body.GetProperty("email").GetString());
        Assert.True(body.TryGetProperty("date_joined", out _)); // snake_case
        Assert.False(body.TryGetProperty("password", out _));   // never leaks the hash
    }

    [Fact]
    public async Task Register_Duplicate_Username_Returns_400_With_Field_Error()
    {
        var client = _factory.CreateClient();
        await client.PostAsJsonAsync("/api/auth/register/", new
        {
            username = "dup", email = "d@x.com", password = "secret123", password2 = "secret123",
        });
        var res = await client.PostAsJsonAsync("/api/auth/register/", new
        {
            username = "dup", email = "d2@x.com", password = "secret123", password2 = "secret123",
        });

        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        var body = await res.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Contains("this username is already taken", body.GetProperty("username")[0].GetString());
    }

    [Fact]
    public async Task Register_Password_Mismatch_Returns_400_NonFieldErrors()
    {
        var client = _factory.CreateClient();
        var res = await client.PostAsJsonAsync("/api/auth/register/", new
        {
            username = "mismatch", email = "m@x.com", password = "secret123", password2 = "different",
        });

        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        var body = await res.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Contains("passwords dont match bro", body.GetProperty("non_field_errors")[0].GetString());
    }

    [Fact]
    public async Task Login_Returns_Access_And_Refresh()
    {
        var client = _factory.CreateClient();
        await client.PostAsJsonAsync("/api/auth/register/", new
        {
            username = "bob", email = "b@x.com", password = "secret123", password2 = "secret123",
        });

        var res = await client.PostAsJsonAsync("/api/auth/login/", new { username = "bob", password = "secret123" });

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var body = await res.Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(string.IsNullOrEmpty(body.GetProperty("access").GetString()));
        Assert.False(string.IsNullOrEmpty(body.GetProperty("refresh").GetString()));
    }

    [Fact]
    public async Task Login_Wrong_Password_Returns_401_With_Detail()
    {
        var client = _factory.CreateClient();
        await client.PostAsJsonAsync("/api/auth/register/", new
        {
            username = "carol", email = "c@x.com", password = "secret123", password2 = "secret123",
        });

        var res = await client.PostAsJsonAsync("/api/auth/login/", new { username = "carol", password = "nope" });

        Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
        var body = await res.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Contains("No active account found", body.GetProperty("detail").GetString());
    }

    [Fact]
    public async Task Profile_Requires_Auth_Then_Returns_Current_User()
    {
        var client = _factory.CreateClient();

        var anon = await client.GetAsync("/api/auth/profile/");
        Assert.Equal(HttpStatusCode.Unauthorized, anon.StatusCode); // [Authorize]

        var (_, userId, username) = await IntegrationHelpers.RegisterAndLoginAsync(_factory, "dave", "d@x.com", "secret123");
        client.DefaultRequestHeaders.Authorization = new("Bearer", (await Login(_factory, "dave", "secret123")));

        var res = await client.GetAsync("/api/auth/profile/");
        var body = await res.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(username, body.GetProperty("username").GetString());
        Assert.Equal(userId, body.GetProperty("id").GetInt64());
    }

    [Fact]
    public async Task ForgotPassword_ResetLink_Uses_Fragment_Not_QueryString()
    {
        var client = _factory.CreateClient();
        await client.PostAsJsonAsync("/api/auth/register/", new
        {
            username = "resetuser", email = "reset@test.com", password = "MySecret123", password2 = "MySecret123"
        });

        _factory.EmailSender.Clear();

        var res = await client.PostAsJsonAsync("/api/auth/forgot-password", new { email = "reset@test.com" });
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);

        var emails = _factory.EmailSender.SentEmails;
        Assert.Single(emails);
        
        var htmlBody = emails[0].HtmlBody;
        var textBody = emails[0].TextBody;
        
        // Assert the link uses fragment format (#token=)
        Assert.Contains("#token=", htmlBody);
        Assert.Contains("#token=", textBody);
        
        // Assert NO token in query string format (?token=)
        Assert.DoesNotContain("?token=", htmlBody);
        Assert.DoesNotContain("?token=", textBody);
        
        // Assert the link path is /reset-password
        Assert.Contains("/reset-password#token=", htmlBody);
        Assert.Contains("/reset-password#token=", textBody);
    }

    private static async Task<string> Login(CustomWebApplicationFactory f, string u, string p)
    {
        var c = f.CreateClient();
        var r = await c.PostAsJsonAsync("/api/auth/login/", new { username = u, password = p });
        return (await r.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("access").GetString()!;
    }
}