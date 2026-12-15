using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ChatRoom.Api.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace ChatRoom.Tests;

// Phase 3A: message requests.
public class Phase3ARequestsTests : IAsyncLifetime
{
    private readonly CustomWebApplicationFactory _factory = new();

    public Task InitializeAsync() { _factory.EnsureDb(); return Task.CompletedTask; }
    public Task DisposeAsync() { _factory.Dispose(); return Task.CompletedTask; }

    private HttpClient Authed(string token)
    {
        var c = _factory.CreateClient();
        c.DefaultRequestHeaders.Authorization = new("Bearer", token);
        return c;
    }

    private async Task<string> RegisterAsync(string username) =>
        (await IntegrationHelpers.RegisterAndLoginAsync(_factory, username, $"{username}@x.com", "secret123")).token;

    [Fact]
    public async Task Create_ListReverseConflict_Idempotent()
    {
        var aliceTok = await RegisterAsync("alice");
        var bobTok = await RegisterAsync("bob");
        var alice = Authed(aliceTok);
        var bob = Authed(bobTok);

        var created = await alice.PostAsJsonAsync("/api/chat/requests", new { to_username = "bob", first_message = "hi bob" });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var dto = await created.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("pending", dto.GetProperty("status").GetString());
        Assert.Equal("hi bob", dto.GetProperty("first_message").GetString());
        var id = dto.GetProperty("id").GetInt64();
        Assert.True(id > 0);

        var bobList = await (await bob.GetAsync("/api/chat/requests?direction=incoming"))
            .Content.ReadFromJsonAsync<JsonElement>();
        Assert.Single(bobList.EnumerateArray());

        // Reverse direction while pending -> 409 with the incoming request id.
        var reverse = await bob.PostAsJsonAsync("/api/chat/requests", new { to_username = "alice", first_message = "hi alice" });
        Assert.Equal(HttpStatusCode.Conflict, reverse.StatusCode);
        var reverseBody = await reverse.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("incoming_request_exists", reverseBody.GetProperty("error").GetString());
        Assert.Equal(id, reverseBody.GetProperty("id").GetInt64());

        // Same-direction re-create is idempotent.
        var again = await alice.PostAsJsonAsync("/api/chat/requests", new { to_username = "bob", first_message = "hi again" });
        Assert.Equal(HttpStatusCode.Created, again.StatusCode);
        Assert.Equal(id, (await again.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt64());

        using var db = _factory.CreateContext();
        Assert.Equal(1, await db.MessageRequests.AsNoTracking()
            .CountAsync(r => r.Status == MessageRequestStatuses.Pending));
    }

    [Fact]
    public async Task Create_ValidationErrors()
    {
        var aliceTok = await RegisterAsync("alice");
        await RegisterAsync("bob");
        var alice = Authed(aliceTok);

        var self = await alice.PostAsJsonAsync("/api/chat/requests", new { to_username = "alice" });
        Assert.Equal(HttpStatusCode.BadRequest, self.StatusCode);
        Assert.Equal("cannot_request_self", (await self.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());

        var missing = await alice.PostAsJsonAsync("/api/chat/requests", new { to_username = "nobodyhere" });
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Equal("user_not_found", (await missing.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());

        var tooLong = await alice.PostAsJsonAsync("/api/chat/requests", new { to_username = "bob", first_message = new string('x', 301) });
        Assert.Equal(HttpStatusCode.BadRequest, tooLong.StatusCode);
        var body = await tooLong.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(body.TryGetProperty("first_message", out _));
    }

    [Fact]
    public async Task Accept_CreatesDirectRoom_Idempotent()
    {
        var aliceTok = await RegisterAsync("alice");
        var bobTok = await RegisterAsync("bob");
        var alice = Authed(aliceTok);
        var bob = Authed(bobTok);

        var created = await alice.PostAsJsonAsync("/api/chat/requests", new { to_username = "bob", first_message = "hello" });
        var id = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt64();

        var accept = await bob.PostAsync($"/api/chat/requests/{id}/accept", null);
        Assert.Equal(HttpStatusCode.OK, accept.StatusCode);
        var slug = (await accept.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("slug").GetString();
        Assert.StartsWith("direct-", slug);

        // Idempotent re-accept returns the same room.
        var again = await bob.PostAsync($"/api/chat/requests/{id}/accept", null);
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Equal(slug, (await again.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("slug").GetString());

        // Both are members now.
        var detail = await alice.GetAsync($"/api/chat/rooms/{slug}/");
        Assert.Equal(HttpStatusCode.OK, detail.StatusCode);

        using var db = _factory.CreateContext();
        Assert.Equal(MessageRequestStatuses.Accepted,
            await db.MessageRequests.AsNoTracking().Where(r => r.Id == id).Select(r => r.Status).FirstAsync());
    }

    [Fact]
    public async Task Decline_CreatesCooldown_SilentRecreate()
    {
        var carolTok = await RegisterAsync("carol");
        var daveTok = await RegisterAsync("dave");
        var carol = Authed(carolTok);
        var dave = Authed(daveTok);

        var created = await carol.PostAsJsonAsync("/api/chat/requests", new { to_username = "dave", first_message = "hi" });
        var id = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt64();

        var decline = await dave.PostAsync($"/api/chat/requests/{id}/decline", null);
        Assert.Equal(HttpStatusCode.OK, decline.StatusCode);
        Assert.Equal("declined", (await decline.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("status").GetString());

        // Within cooldown: same 201 success shape, id=0, nothing created.
        var recreated = await carol.PostAsJsonAsync("/api/chat/requests", new { to_username = "dave", first_message = "hi again" });
        Assert.Equal(HttpStatusCode.Created, recreated.StatusCode);
        Assert.Equal(0, (await recreated.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt64());

        using var db = _factory.CreateContext();
        Assert.Equal(0, await db.MessageRequests.AsNoTracking()
            .CountAsync(r => r.Status == MessageRequestStatuses.Pending));
        Assert.Equal(1, await db.MessageRequests.AsNoTracking()
            .CountAsync(r => r.Status == MessageRequestStatuses.Declined));
    }

    [Fact]
    public async Task Cancel_ThenAcceptRejected()
    {
        var eveTok = await RegisterAsync("eve");
        var frankTok = await RegisterAsync("frank");
        var eve = Authed(eveTok);
        var frank = Authed(frankTok);

        var created = await eve.PostAsJsonAsync("/api/chat/requests", new { to_username = "frank" });
        var id = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt64();

        var cancel = await eve.DeleteAsync($"/api/chat/requests/{id}");
        Assert.Equal(HttpStatusCode.OK, cancel.StatusCode);
        Assert.Equal("cancelled", (await cancel.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("status").GetString());

        var accept = await frank.PostAsync($"/api/chat/requests/{id}/accept", null);
        Assert.Equal(HttpStatusCode.Conflict, accept.StatusCode);
    }

    [Fact]
    public async Task ExpiredRequest_CannotBeAccepted()
    {
        var ginaTok = await RegisterAsync("gina");
        var hankTok = await RegisterAsync("hank");
        var gina = Authed(ginaTok);
        var hank = Authed(hankTok);

        var created = await gina.PostAsJsonAsync("/api/chat/requests", new { to_username = "hank" });
        var id = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt64();

        using (var db = _factory.CreateContext())
        {
            var row = await db.MessageRequests.FirstAsync(r => r.Id == id);
            row.ExpiresAt = DateTime.UtcNow.AddMinutes(-1);
            await db.SaveChangesAsync();
        }

        var accept = await hank.PostAsync($"/api/chat/requests/{id}/accept", null);
        Assert.Equal(HttpStatusCode.Conflict, accept.StatusCode);

        var list = await (await hank.GetAsync("/api/chat/requests?direction=incoming"))
            .Content.ReadFromJsonAsync<JsonElement>();
        Assert.Empty(list.EnumerateArray());
    }
}

// Phase 3A daily cap (env-configured like RoomsLimitsTests).
public class Phase3ADailyCapTests : IAsyncLifetime
{
    private CustomWebApplicationFactory _factory = null!;

    public async Task InitializeAsync()
    {
        Environment.SetEnvironmentVariable("Requests__MaxPerDay", "2");
        _factory = new CustomWebApplicationFactory();
        _factory.EnsureDb();
        await Task.CompletedTask;
    }

    public Task DisposeAsync()
    {
        _factory.Dispose();
        Environment.SetEnvironmentVariable("Requests__MaxPerDay", null);
        return Task.CompletedTask;
    }

    private HttpClient Authed(string token)
    {
        var c = _factory.CreateClient();
        c.DefaultRequestHeaders.Authorization = new("Bearer", token);
        return c;
    }

    [Fact]
    public async Task DailyCap_ThirdRequest_429WithRetryAfter()
    {
        var (aliceTok, _, _) = await IntegrationHelpers.RegisterAndLoginAsync(_factory, "alice", "a@x.com", "secret123");
        await IntegrationHelpers.RegisterAndLoginAsync(_factory, "bob", "b@x.com", "secret123");
        await IntegrationHelpers.RegisterAndLoginAsync(_factory, "carol", "c@x.com", "secret123");
        await IntegrationHelpers.RegisterAndLoginAsync(_factory, "dave", "d@x.com", "secret123");
        var alice = Authed(aliceTok);

        Assert.Equal(HttpStatusCode.Created, (await alice.PostAsJsonAsync("/api/chat/requests", new { to_username = "bob" })).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await alice.PostAsJsonAsync("/api/chat/requests", new { to_username = "carol" })).StatusCode);
        var third = await alice.PostAsJsonAsync("/api/chat/requests", new { to_username = "dave" });
        Assert.Equal(HttpStatusCode.TooManyRequests, third.StatusCode);
        var body = await third.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("request_limit_reached", body.GetProperty("error").GetString());
        Assert.True(body.GetProperty("retry_after_seconds").GetInt32() > 0);
        Assert.True(third.Headers.Contains("Retry-After"));
    }
}
