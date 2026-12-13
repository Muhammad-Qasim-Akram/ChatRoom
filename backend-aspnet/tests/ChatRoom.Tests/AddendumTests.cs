using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Xunit;

namespace ChatRoom.Tests;

// Addendum A: room_activity on /ws/user goes to every member's sockets with
// {type, room_slug, last_message, unread_count}; the sender's unread_count is
// unchanged by their own message; non-members receive nothing.
public class AddendumRoomActivityTests : IAsyncLifetime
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

    [Fact]
    public async Task RoomActivity_MembersOnly_SenderUnreadUnchanged()
    {
        var (aliceTok, _, _) = await IntegrationHelpers.RegisterAndLoginAsync(_factory, "alice", "a@x.com", "secret123");
        var (bobTok, _, _) = await IntegrationHelpers.RegisterAndLoginAsync(_factory, "bob", "b@x.com", "secret123");
        var (carolTok, _, _) = await IntegrationHelpers.RegisterAndLoginAsync(_factory, "carol", "c@x.com", "secret123");
        var (daveTok, _, _) = await IntegrationHelpers.RegisterAndLoginAsync(_factory, "dave", "d@x.com", "secret123");
        var alice = Authed(aliceTok);

        // Group room (2+ others): members alice+bob+carol; dave is the outsider.
        var created = await alice.PostAsJsonAsync("/api/chat/rooms/", new { name = "Widewood", members = new[] { "bob", "carol" } });
        created.EnsureSuccessStatusCode();
        var slug = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("slug").GetString()!;

        using var aliceUser = await TestWebSocket.ConnectAsync(_factory.Server, $"/ws/user/?token={Uri.EscapeDataString(aliceTok)}&client_id=alice-dev");
        using var bobUser = await TestWebSocket.ConnectAsync(_factory.Server, $"/ws/user/?token={Uri.EscapeDataString(bobTok)}&client_id=bob-dev");
        using var daveUser = await TestWebSocket.ConnectAsync(_factory.Server, $"/ws/user/?token={Uri.EscapeDataString(daveTok)}&client_id=dave-dev");
        using var bobChat = await TestWebSocket.ConnectAsync(_factory.Server, $"/ws/chat/{slug}/?token={Uri.EscapeDataString(bobTok)}");
        using var aliceChat = await TestWebSocket.ConnectAsync(_factory.Server, $"/ws/chat/{slug}/?token={Uri.EscapeDataString(aliceTok)}");

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        // Bob sends two messages: alice's unread climbs 1 -> 2, bob's own frames stay 0.
        await TestWebSocket.SendAsync(bobChat, JsonSerializer.Serialize(new { type = "message", message = "one" }));
        var a1 = await TestWebSocket.ReceiveTypeAsync(aliceUser, "room_activity", cts.Token);
        Assert.Equal(1, a1.GetProperty("unread_count").GetInt32());
        Assert.Equal(slug, a1.GetProperty("room_slug").GetString());
        Assert.Equal("one", a1.GetProperty("last_message").GetProperty("preview").GetString());
        var b1 = await TestWebSocket.ReceiveTypeAsync(bobUser, "room_activity", cts.Token);
        Assert.Equal(0, b1.GetProperty("unread_count").GetInt32());

        await TestWebSocket.SendAsync(bobChat, JsonSerializer.Serialize(new { type = "message", message = "two" }));
        var a2 = await TestWebSocket.ReceiveTypeAsync(aliceUser, "room_activity", cts.Token);
        Assert.Equal(2, a2.GetProperty("unread_count").GetInt32());
        Assert.Equal("two", a2.GetProperty("last_message").GetProperty("preview").GetString());
        var b2 = await TestWebSocket.ReceiveTypeAsync(bobUser, "room_activity", cts.Token);
        Assert.Equal(0, b2.GetProperty("unread_count").GetInt32());

        // Alice sends: her read pointer advances to her own message (documented
        // behavior), so her unread clears to 0; bob now has 1 unread (alice's).
        await TestWebSocket.SendAsync(aliceChat, JsonSerializer.Serialize(new { type = "message", message = "three" }));
        var a3 = await TestWebSocket.ReceiveTypeAsync(aliceUser, "room_activity", cts.Token);
        Assert.Equal(0, a3.GetProperty("unread_count").GetInt32());
        Assert.Equal("three", a3.GetProperty("last_message").GetProperty("preview").GetString());
        Assert.Equal("alice", a3.GetProperty("last_message").GetProperty("sender_username").GetString());
        var b3 = await TestWebSocket.ReceiveTypeAsync(bobUser, "room_activity", cts.Token);
        Assert.Equal(1, b3.GetProperty("unread_count").GetInt32());

        // Dave is not a member: no room_activity (or anything) arrives.
        using var carolCts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => TestWebSocket.ReceiveAsync(daveUser, carolCts.Token));
        _ = carolTok;
    }
}

// Addendum B (two accounts): a non-discoverable member is hidden from the
// other account in member_previews and GET /rooms/{slug}/members on a public
// room — for co-member callers too — until they become contacts. The hidden
// user still sees themselves; member_count totals are unaffected.
public class AddendumMemberVisibilityTests : IAsyncLifetime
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

    private static List<string?> Names(JsonElement items) =>
        items.EnumerateArray().Select(i => i.GetProperty("username").GetString()).ToList();

    [Fact]
    public async Task NonDiscoverable_HiddenFromCoMember_UntilContacts()
    {
        var (aliceTok, _, _) = await IntegrationHelpers.RegisterAndLoginAsync(_factory, "alice", "a@x.com", "secret123");
        var (bobTok, _, _) = await IntegrationHelpers.RegisterAndLoginAsync(_factory, "bob", "b@x.com", "secret123");
        var (carolTok, _, _) = await IntegrationHelpers.RegisterAndLoginAsync(_factory, "carol", "c@x.com", "secret123");
        var alice = Authed(aliceTok);
        var bob = Authed(bobTok);

        // Group room (2+ others): alice+bob+carol. Exactly one other would be a direct room.
        var created = await alice.PostAsJsonAsync("/api/chat/rooms/", new { name = "Nowhere", members = new[] { "bob", "carol" } });
        created.EnsureSuccessStatusCode();
        var slug = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("slug").GetString()!;

        await bob.PutAsJsonAsync("/api/chat/settings", new { discoverable = false });

        // Alice (co-member, not bob's contact): bob hidden everywhere; carol visible.
        var aliceMembers = await (await alice.GetAsync($"/api/chat/rooms/{slug}/members/"))
            .Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(new List<string?> { "alice", "carol" }, Names(aliceMembers.GetProperty("items")));

        var preview = await (await alice.GetAsync("/api/chat/rooms/preview"))
            .Content.ReadFromJsonAsync<JsonElement>();
        var item = preview.GetProperty("items").EnumerateArray()
            .Single(i => i.GetProperty("slug").GetString() == slug);
        var previewNames = item.GetProperty("member_previews").EnumerateArray()
            .Select(p => p.GetProperty("username").GetString()).ToList();
        Assert.DoesNotContain("bob", previewNames);
        Assert.Contains("carol", previewNames);
        Assert.Equal(3, item.GetProperty("member_count").GetInt32());

        var detail = await (await alice.GetAsync($"/api/chat/rooms/{slug}"))
            .Content.ReadFromJsonAsync<JsonElement>();
        Assert.DoesNotContain("bob", Names(detail.GetProperty("members")));

        // Bob sees himself (and alice, who is discoverable).
        var bobMembers = await (await bob.GetAsync($"/api/chat/rooms/{slug}/members/"))
            .Content.ReadFromJsonAsync<JsonElement>();
        var bobNames = Names(bobMembers.GetProperty("items"));
        Assert.Contains("bob", bobNames);
        Assert.Contains("alice", bobNames);

        // Become contacts (direct room): bob becomes visible to alice.
        var direct = await alice.PostAsJsonAsync("/api/chat/rooms/", new { members = new[] { "bob" } });
        direct.EnsureSuccessStatusCode();
        var aliceMembers2 = await (await alice.GetAsync($"/api/chat/rooms/{slug}/members/"))
            .Content.ReadFromJsonAsync<JsonElement>();
        Assert.Contains("bob", Names(aliceMembers2.GetProperty("items")));
        _ = carolTok;
    }
}

// Addendum C: Rooms:MaxMembersPerRoom caps join + add with 409 room_full.
// Env-configured factory (cap = 3), same pattern as Phase1RateLimitTests.
public class AddendumRoomFullTests : IAsyncLifetime
{
    private CustomWebApplicationFactory _factory = null!;

    public async Task InitializeAsync()
    {
        Environment.SetEnvironmentVariable("Rooms__MaxMembersPerRoom", "3");
        _factory = new CustomWebApplicationFactory();
        _factory.EnsureDb();
        await Task.CompletedTask;
    }

    public Task DisposeAsync()
    {
        _factory.Dispose();
        Environment.SetEnvironmentVariable("Rooms__MaxMembersPerRoom", null);
        return Task.CompletedTask;
    }

    private HttpClient Authed(string token)
    {
        var c = _factory.CreateClient();
        c.DefaultRequestHeaders.Authorization = new("Bearer", token);
        return c;
    }

    [Fact]
    public async Task JoinAndAdd_Return409RoomFull_WhenAtCap()
    {
        var (ownerTok, _, _) = await IntegrationHelpers.RegisterAndLoginAsync(_factory, "owner", "o@x.com", "secret123");
        var (m2Tok, _, _) = await IntegrationHelpers.RegisterAndLoginAsync(_factory, "m2", "m2@x.com", "secret123");
        var (m3Tok, _, _) = await IntegrationHelpers.RegisterAndLoginAsync(_factory, "m3", "m3@x.com", "secret123");
        var (joinerTok, _, _) = await IntegrationHelpers.RegisterAndLoginAsync(_factory, "joiner", "j@x.com", "secret123");
        var (targetTok, _, _) = await IntegrationHelpers.RegisterAndLoginAsync(_factory, "target", "t@x.com", "secret123");

        var owner = Authed(ownerTok);

        // Room at cap: owner + m2 + m3 = 3.
        var created = await owner.PostAsJsonAsync("/api/chat/rooms/", new { name = "Fullhouse", members = new[] { "m2", "m3" } });
        created.EnsureSuccessStatusCode();
        var createdBody = await created.Content.ReadFromJsonAsync<JsonElement>();
        var slug = createdBody.GetProperty("slug").GetString()!;
        Assert.Equal(3, createdBody.GetProperty("members_count").GetInt32());

        // Join beyond the cap -> 409 room_full.
        var joiner = Authed(joinerTok);
        var join = await joiner.PostAsync($"/api/chat/rooms/{slug}/join", null);
        Assert.Equal(HttpStatusCode.Conflict, join.StatusCode);
        Assert.Equal("room_full", (await join.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());

        // Add beyond the cap -> 409 room_full (whole add rejected).
        var target = Authed(targetTok);
        await target.PutAsJsonAsync("/api/chat/settings", new { add_to_groups = "everyone" });
        var add = await owner.PostAsJsonAsync($"/api/chat/rooms/{slug}/members", new { members = new[] { "target" } });
        Assert.Equal(HttpStatusCode.Conflict, add.StatusCode);
        Assert.Equal("room_full", (await add.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());

        // Sanity: re-joining as an existing member is not blocked by the cap.
        var m2 = Authed(m2Tok);
        var rejoin = await m2.PostAsync($"/api/chat/rooms/{slug}/join", null);
        Assert.Equal(HttpStatusCode.OK, rejoin.StatusCode);

        _ = m2Tok; _ = m3Tok;
    }
}
