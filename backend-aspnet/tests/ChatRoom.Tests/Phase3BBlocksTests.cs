using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ChatRoom.Api.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace ChatRoom.Tests;

// Phase 3B: blocks + reports and their cross-cutting effects.
public class Phase3BBlocksTests : IAsyncLifetime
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

    private async Task<(HttpClient Alice, HttpClient Bob, string Slug, long RoomId)> DirectAsync()
    {
        var aliceTok = await RegisterAsync("alice");
        var bobTok = await RegisterAsync("bob");
        var alice = Authed(aliceTok);
        var bob = Authed(bobTok);
        var created = await alice.PostAsJsonAsync("/api/chat/rooms/", new { members = new[] { "bob" } });
        created.EnsureSuccessStatusCode();
        var body = await created.Content.ReadFromJsonAsync<JsonElement>();
        return (alice, bob, body.GetProperty("slug").GetString()!, body.GetProperty("id").GetInt64());
    }

    [Fact]
    public async Task Block_CancelsPendingRequests_AndRequestsBecomeSilent()
    {
        var aliceTok = await RegisterAsync("alice");
        var bobTok = await RegisterAsync("bob");
        var alice = Authed(aliceTok);
        var bob = Authed(bobTok);

        var created = await alice.PostAsJsonAsync("/api/chat/requests", new { to_username = "bob", first_message = "hi" });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);

        var block = await bob.PostAsync("/api/chat/blocks/alice", null);
        Assert.Equal(HttpStatusCode.Created, block.StatusCode);

        using (var db = _factory.CreateContext())
        {
            Assert.Equal(MessageRequestStatuses.Cancelled,
                await db.MessageRequests.AsNoTracking().Select(r => r.Status).FirstAsync());
        }

        // Both directions now silently "succeed" with id=0 and create nothing.
        var aliceRetry = await alice.PostAsJsonAsync("/api/chat/requests", new { to_username = "bob" });
        Assert.Equal(HttpStatusCode.Created, aliceRetry.StatusCode);
        Assert.Equal(0, (await aliceRetry.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt64());

        var bobRetry = await bob.PostAsJsonAsync("/api/chat/requests", new { to_username = "alice" });
        Assert.Equal(HttpStatusCode.Created, bobRetry.StatusCode);
        Assert.Equal(0, (await bobRetry.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt64());

        using var verify = _factory.CreateContext();
        Assert.Equal(0, await verify.MessageRequests.AsNoTracking()
            .CountAsync(r => r.Status == MessageRequestStatuses.Pending));
    }

    [Fact]
    public async Task Block_ListUnblock_Idempotent()
    {
        var aliceTok = await RegisterAsync("alice");
        await RegisterAsync("bob");
        var alice = Authed(aliceTok);

        var first = await alice.PostAsync("/api/chat/blocks/bob", null);
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        var again = await alice.PostAsync("/api/chat/blocks/bob", null);
        Assert.Equal(HttpStatusCode.Created, again.StatusCode);

        var list = await (await alice.GetAsync("/api/chat/blocks"))
            .Content.ReadFromJsonAsync<JsonElement>();
        Assert.Single(list.EnumerateArray());
        Assert.Equal("bob", list[0].GetProperty("username").GetString());

        Assert.Equal(HttpStatusCode.NoContent, (await alice.DeleteAsync("/api/chat/blocks/bob")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await alice.DeleteAsync("/api/chat/blocks/bob")).StatusCode);

        var empty = await (await alice.GetAsync("/api/chat/blocks"))
            .Content.ReadFromJsonAsync<JsonElement>();
        Assert.Empty(empty.EnumerateArray());
    }

    [Fact]
    public async Task Block_HidesUsersFromSearchAndPresence()
    {
        var (alice, bob, _, _) = await DirectAsync();
        var block = await alice.PostAsync("/api/chat/blocks/bob", null);
        Assert.Equal(HttpStatusCode.Created, block.StatusCode);

        var aliceSearch = await (await alice.GetAsync("/api/chat/users/search/?q=bob"))
            .Content.ReadFromJsonAsync<JsonElement>();
        Assert.DoesNotContain(aliceSearch.EnumerateArray(), e => e.GetProperty("username").GetString() == "bob");

        var bobSearch = await (await bob.GetAsync("/api/chat/users/search/?q=alice"))
            .Content.ReadFromJsonAsync<JsonElement>();
        Assert.DoesNotContain(bobSearch.EnumerateArray(), e => e.GetProperty("username").GetString() == "alice");

        var presence = await (await alice.GetAsync("/api/chat/presence/?usernames=bob"))
            .Content.ReadFromJsonAsync<JsonElement>();
        Assert.Empty(presence.EnumerateArray());
    }

    [Fact]
    public async Task Block_GroupAddSkippedSilently()
    {
        var aliceTok = await RegisterAsync("alice");
        await RegisterAsync("bob");
        await RegisterAsync("carol");
        var alice = Authed(aliceTok);

        Assert.Equal(HttpStatusCode.Created, (await alice.PostAsync("/api/chat/blocks/bob", null)).StatusCode);

        var created = await alice.PostAsJsonAsync("/api/chat/rooms/", new { name = "Blocked Group", members = new[] { "bob", "carol" } });
        created.EnsureSuccessStatusCode();
        var body = await created.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(2, body.GetProperty("members_count").GetInt32());

        var members = await (await alice.GetAsync("/api/chat/rooms/blocked-group/members/"))
            .Content.ReadFromJsonAsync<JsonElement>();
        var names = members.GetProperty("items").EnumerateArray()
            .Select(m => m.GetProperty("username").GetString()).ToList();
        Assert.DoesNotContain("bob", names);
        Assert.Contains("carol", names);
    }

    [Fact]
    public async Task Block_DirectMessageCannotSend_AndTypingSuppressed()
    {
        var (alice, bob, slug, roomId) = await DirectAsync();
        Assert.Equal(HttpStatusCode.Created, (await bob.PostAsync("/api/chat/blocks/alice", null)).StatusCode);

        // Tokens for sockets: re-login (RegisterAndLogin tokens still valid, but
        // DirectAsync only returned clients; log in fresh).
        var aliceTok = await LoginAsync("alice");
        var bobTok = await LoginAsync("bob");
        using var aliceWs = await TestWebSocket.ConnectAsync(_factory.Server, $"/ws/chat/{slug}/?token={Uri.EscapeDataString(aliceTok)}");
        using var bobWs = await TestWebSocket.ConnectAsync(_factory.Server, $"/ws/chat/{slug}/?token={Uri.EscapeDataString(bobTok)}");

        await TestWebSocket.SendAsync(aliceWs, JsonSerializer.Serialize(new { type = "message", message = "hello?", client_message_id = "m1" }));
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var error = await TestWebSocket.ReceiveTypeAsync(aliceWs, "message_error", cts.Token);
        Assert.Equal("cannot_send", error.GetProperty("code").GetString());

        // Bob receives nothing.
        using var cts2 = new CancellationTokenSource(TimeSpan.FromMilliseconds(1200));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            TestWebSocket.ReceiveTypeAsync(bobWs, "message", cts2.Token));

        using var db = _factory.CreateContext();
        Assert.Equal(0, await db.Messages.AsNoTracking().CountAsync(m => m.RoomId == roomId));

        // Typing across the block is suppressed too.
        await TestWebSocket.SendAsync(aliceWs, "{\"type\":\"typing\",\"state\":\"start\"}");
        using var cts3 = new CancellationTokenSource(TimeSpan.FromMilliseconds(1200));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            TestWebSocket.ReceiveTypeAsync(bobWs, "typing", cts3.Token));
    }

    [Fact]
    public async Task Block_CallIsNeutralUnavailable_NoRingToBlocked()
    {
        var (alice, bob, slug, _) = await DirectAsync();
        var aliceTok = await LoginAsync("alice");
        var bobTok = await LoginAsync("bob");

        // Bob online on /ws/user (ringable), then alice blocks bob.
        var wsClient = _factory.Server.CreateWebSocketClient();
        using var bobUserWs = await wsClient.ConnectAsync(
            new Uri($"ws://localhost/ws/user/?token={Uri.EscapeDataString(bobTok)}&client_id=bob-dev"),
            CancellationToken.None);
        Assert.Equal(HttpStatusCode.Created, (await alice.PostAsync("/api/chat/blocks/bob", null)).StatusCode);

        var start = await alice.PostAsJsonAsync("/api/calls", new { room_slug = slug, type = "audio" });
        Assert.Equal(HttpStatusCode.OK, start.StatusCode);
        var call = await start.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("busy", call.GetProperty("status").GetString());

        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(1500));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            TestWebSocket.ReceiveTypeAsync(bobUserWs, "call_ringing", cts.Token));
        _ = bob;
    }

    private async Task<string> LoginAsync(string username)
    {
        var client = _factory.CreateClient();
        var res = await client.PostAsJsonAsync("/api/auth/login/", new { username, password = "secret123" });
        res.EnsureSuccessStatusCode();
        return (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("access").GetString()!;
    }

    [Fact]
    public async Task Report_Created202_AndValidation()
    {
        var aliceTok = await RegisterAsync("alice");
        await RegisterAsync("bob");
        var alice = Authed(aliceTok);

        var ok = await alice.PostAsJsonAsync("/api/chat/reports", new { username = "bob", reason = "spam", details = "sent links" });
        Assert.Equal(HttpStatusCode.Accepted, ok.StatusCode);
        Assert.True((await ok.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt64() > 0);

        var badReason = await alice.PostAsJsonAsync("/api/chat/reports", new { username = "bob", reason = "rude" });
        Assert.Equal(HttpStatusCode.BadRequest, badReason.StatusCode);
        Assert.True((await badReason.Content.ReadFromJsonAsync<JsonElement>()).TryGetProperty("reason", out _));

        var longDetails = await alice.PostAsJsonAsync("/api/chat/reports", new { username = "bob", reason = "other", details = new string('x', 501) });
        Assert.Equal(HttpStatusCode.BadRequest, longDetails.StatusCode);

        var badMessage = await alice.PostAsJsonAsync("/api/chat/reports", new { username = "bob", reason = "harassment", message_id = 999999 });
        Assert.Equal(HttpStatusCode.BadRequest, badMessage.StatusCode);

        var missingUser = await alice.PostAsJsonAsync("/api/chat/reports", new { username = "ghostuser", reason = "spam" });
        Assert.Equal(HttpStatusCode.NotFound, missingUser.StatusCode);
    }
}

// Phase 3B report daily cap (env-configured).
public class Phase3BReportCapTests : IAsyncLifetime
{
    private CustomWebApplicationFactory _factory = null!;

    public async Task InitializeAsync()
    {
        Environment.SetEnvironmentVariable("Reports__MaxPerDay", "2");
        _factory = new CustomWebApplicationFactory();
        _factory.EnsureDb();
        await Task.CompletedTask;
    }

    public Task DisposeAsync()
    {
        _factory.Dispose();
        Environment.SetEnvironmentVariable("Reports__MaxPerDay", null);
        return Task.CompletedTask;
    }

    private HttpClient Authed(string token)
    {
        var c = _factory.CreateClient();
        c.DefaultRequestHeaders.Authorization = new("Bearer", token);
        return c;
    }

    [Fact]
    public async Task ReportCap_ThirdReport_429()
    {
        var (aliceTok, _, _) = await IntegrationHelpers.RegisterAndLoginAsync(_factory, "alice", "a@x.com", "secret123");
        await IntegrationHelpers.RegisterAndLoginAsync(_factory, "bob", "b@x.com", "secret123");
        var alice = Authed(aliceTok);

        Assert.Equal(HttpStatusCode.Accepted, (await alice.PostAsJsonAsync("/api/chat/reports", new { username = "bob", reason = "spam" })).StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, (await alice.PostAsJsonAsync("/api/chat/reports", new { username = "bob", reason = "spam" })).StatusCode);
        var third = await alice.PostAsJsonAsync("/api/chat/reports", new { username = "bob", reason = "spam" });
        Assert.Equal(HttpStatusCode.TooManyRequests, third.StatusCode);
        var body = await third.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("report_limit_reached", body.GetProperty("error").GetString());
        Assert.True(body.GetProperty("retry_after_seconds").GetInt32() > 0);
    }
}
