using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace ChatRoom.Tests;

// Step 3: room fields (Part A), read state (Part B), preview list (Part C),
// discover/join (Part D) and members/ownership (Part E).
public class RoomsReadStateTests : IAsyncLifetime
{
    private readonly CustomWebApplicationFactory _factory = new();

    public Task InitializeAsync() { _factory.EnsureDb(); _factory.CleanDatabase(); return Task.CompletedTask; }
    public Task DisposeAsync() { _factory.Dispose(); return Task.CompletedTask; }

    private async Task<HttpClient> ClientForAsync(string username)
    {
        var login = _factory.CreateClient();
        var res = await login.PostAsJsonAsync("/api/auth/login/", new { username, password = "secret123" });
        var token = (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("access").GetString()!;
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new("Bearer", token);
        return client;
    }

    // Seeds a message directly and advances the room's last-message pointer,
    // mimicking RealtimeService.SaveMessageAsync (covered by RealtimeServiceTests).
    private async Task<long> SeedMessageAsync(long roomId, long senderId, string content, DateTime ts)
    {
        using var db = _factory.CreateContext();
        var msg = new ChatRoom.Api.Data.Entities.Message
        {
            RoomId = roomId, SenderId = senderId, Content = content, Timestamp = ts,
        };
        db.Messages.Add(msg);
        await db.SaveChangesAsync();
        var room = await db.Rooms.FirstAsync(r => r.Id == roomId);
        room.LastMessageId = msg.Id;
        room.LastMessageAt = ts;
        await db.SaveChangesAsync();
        return msg.Id;
    }

    [Fact]
    public async Task CreateRoom_StoresDescriptionAndTags_AndValidates()
    {
        await IntegrationHelpers.RegisterAndLoginAsync(_factory, "alice", "a@x.com", "secret123");
        var alice = await ClientForAsync("alice");

        var res = await alice.PostAsJsonAsync("/api/chat/rooms/", new
        {
            name = "Music Club",
            description = "All about music",
            tags = new[] { "Music", "live", "music" },
        });
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        var body = await res.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("All about music", body.GetProperty("description").GetString());
        Assert.Equal(new[] { "music", "live" }, body.GetProperty("tags").EnumerateArray().Select(t => t.GetString()).ToArray());

        var tooMany = await alice.PostAsJsonAsync("/api/chat/rooms/", new
        {
            name = "Taggy",
            tags = new[] { "aa", "bb", "cc", "dd", "ee", "ff" },
        });
        Assert.Equal(HttpStatusCode.BadRequest, tooMany.StatusCode);
        Assert.True((await tooMany.Content.ReadFromJsonAsync<JsonElement>()).TryGetProperty("tags", out _));

        var badTag = await alice.PostAsJsonAsync("/api/chat/rooms/", new
        {
            name = "Taggy",
            tags = new[] { "a" },
        });
        Assert.Equal(HttpStatusCode.BadRequest, badTag.StatusCode);

        var longDesc = await alice.PostAsJsonAsync("/api/chat/rooms/", new
        {
            name = "Taggy",
            description = new string('x', 201),
        });
        Assert.Equal(HttpStatusCode.BadRequest, longDesc.StatusCode);
        Assert.True((await longDesc.Content.ReadFromJsonAsync<JsonElement>()).TryGetProperty("description", out _));
    }

    [Fact]
    public async Task PatchRoom_OwnerOnly_SlugStable_AndValidates()
    {
        await IntegrationHelpers.RegisterAndLoginAsync(_factory, "alice", "a@x.com", "secret123");
        await IntegrationHelpers.RegisterAndLoginAsync(_factory, "bob", "b@x.com", "secret123");
        await IntegrationHelpers.RegisterAndLoginAsync(_factory, "charlie", "c@x.com", "secret123");
        var alice = await ClientForAsync("alice");
        var bob = await ClientForAsync("bob");

        var created = await (await alice.PostAsJsonAsync("/api/chat/rooms/", new
        {
            name = "Old Name",
            members = new[] { "bob", "charlie" },
        })).Content.ReadFromJsonAsync<JsonElement>();
        var slug = created.GetProperty("slug").GetString();
        Assert.Equal("old-name", slug);

        // Non-owner member cannot update.
        var forbidden = await bob.PatchAsJsonAsync($"/api/chat/rooms/{slug}/", new { description = "hijack" });
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);

        // Owner renames; slug stays stable.
        var patched = await alice.PatchAsJsonAsync($"/api/chat/rooms/{slug}/", new
        {
            name = "New Name",
            description = "Fresh description",
            tags = new[] { "news" },
        });
        Assert.Equal(HttpStatusCode.OK, patched.StatusCode);
        var patchedBody = await patched.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("New Name", patchedBody.GetProperty("name").GetString());
        Assert.Equal("old-name", patchedBody.GetProperty("slug").GetString());
        Assert.Equal("Fresh description", patchedBody.GetProperty("description").GetString());

        // Duplicate name rejected.
        await alice.PostAsJsonAsync("/api/chat/rooms/", new { name = "Other Room" });
        var dup = await alice.PatchAsJsonAsync($"/api/chat/rooms/{slug}/", new { name = "Other Room" });
        Assert.Equal(HttpStatusCode.BadRequest, dup.StatusCode);
        Assert.True((await dup.Content.ReadFromJsonAsync<JsonElement>()).TryGetProperty("name", out _));

        // Over-long description rejected.
        var longDesc = await alice.PatchAsJsonAsync($"/api/chat/rooms/{slug}/", new { description = new string('y', 201) });
        Assert.Equal(HttpStatusCode.BadRequest, longDesc.StatusCode);
    }

    [Fact]
    public async Task PreviewList_UnreadOrderingPagination_AndMarkRead()
    {
        var (_, aliceId, _) = await IntegrationHelpers.RegisterAndLoginAsync(_factory, "alice", "a@x.com", "secret123");
        var (_, bobId, _) = await IntegrationHelpers.RegisterAndLoginAsync(_factory, "bob", "b@x.com", "secret123");
        await IntegrationHelpers.RegisterAndLoginAsync(_factory, "charlie", "c@x.com", "secret123");
        var alice = await ClientForAsync("alice");
        var charlie = await ClientForAsync("charlie");

        var alpha = await (await alice.PostAsJsonAsync("/api/chat/rooms/", new { name = "Alpha" }))
            .Content.ReadFromJsonAsync<JsonElement>();
        var beta = await (await alice.PostAsJsonAsync("/api/chat/rooms/", new { name = "Beta" }))
            .Content.ReadFromJsonAsync<JsonElement>();
        var alphaId = alpha.GetProperty("id").GetInt64();
        var betaId = beta.GetProperty("id").GetInt64();

        var baseTs = DateTime.UtcNow;
        var firstId = await SeedMessageAsync(alphaId, bobId, "first", baseTs);
        var mineId = await SeedMessageAsync(alphaId, aliceId, "mine", baseTs.AddMinutes(1));
        await SeedMessageAsync(alphaId, bobId, new string('b', 150), baseTs.AddMinutes(2));
        await SeedMessageAsync(betaId, bobId, "old beta", baseTs.AddDays(-1));

        // Page 1 (limit=1): Alpha first because its last activity is newest,
        // even though Beta was created later.
        var page1Res = await alice.GetAsync("/api/chat/rooms/preview/?limit=1");
        Assert.Equal(HttpStatusCode.OK, page1Res.StatusCode);
        var page1 = await page1Res.Content.ReadFromJsonAsync<JsonElement>();
        var item = page1.GetProperty("items")[0];
        Assert.Equal("alpha", item.GetProperty("slug").GetString());
        Assert.Equal("owner", item.GetProperty("role").GetString());
        Assert.Equal(2, item.GetProperty("unread_count").GetInt32()); // bob's 2 messages, not alice's own
        var last = item.GetProperty("last_message");
        Assert.Equal("text", last.GetProperty("kind").GetString());
        Assert.Equal("bob", last.GetProperty("sender_username").GetString());
        Assert.Equal(120, last.GetProperty("preview").GetString()!.Length);
        var cursor = page1.GetProperty("next_cursor").GetString();
        Assert.False(string.IsNullOrEmpty(cursor));

        // Page 2 via cursor: Beta, no further cursor.
        var page2 = await (await alice.GetAsync($"/api/chat/rooms/preview/?limit=1&cursor={Uri.EscapeDataString(cursor!)}"))
            .Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("beta", page2.GetProperty("items")[0].GetProperty("slug").GetString());
        Assert.Equal(JsonValueKind.Null, page2.GetProperty("next_cursor").ValueKind);

        // Mark read up to alice's own message: only bob's newest remains unread.
        var read1 = await alice.PostAsJsonAsync("/api/chat/rooms/alpha/read/", new { up_to_message_id = mineId });
        Assert.Equal(HttpStatusCode.OK, read1.StatusCode);
        Assert.Equal(1, (await read1.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("unread_count").GetInt32());

        // Marking read to an earlier message never regresses the pointer.
        var read2 = await alice.PostAsJsonAsync("/api/chat/rooms/alpha/mark-read/", new { up_to_message_id = firstId });
        Assert.Equal(1, (await read2.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("unread_count").GetInt32());

        // Unknown message in this room -> 400; non-member -> 404.
        var bad = await alice.PostAsJsonAsync("/api/chat/rooms/alpha/read/", new { up_to_message_id = 999999 });
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        var outsider = await charlie.PostAsJsonAsync("/api/chat/rooms/alpha/read/", new { up_to_message_id = mineId });
        Assert.Equal(HttpStatusCode.NotFound, outsider.StatusCode);
    }

    [Fact]
    public async Task Discover_AndJoinPublicRoom_Idempotent()
    {
        await IntegrationHelpers.RegisterAndLoginAsync(_factory, "alice", "a@x.com", "secret123");
        await IntegrationHelpers.RegisterAndLoginAsync(_factory, "bob", "b@x.com", "secret123");
        var alice = await ClientForAsync("alice");
        var bob = await ClientForAsync("bob");

        await alice.PostAsJsonAsync("/api/chat/rooms/", new
        {
            name = "Music Lovers",
            description = "All about music",
            tags = new[] { "music" },
        });
        await alice.PostAsJsonAsync("/api/chat/rooms/", new { name = "Secret Club", type = "private" });

        var found = await (await bob.GetAsync("/api/chat/rooms/discover/?q=music"))
            .Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(1, found.GetProperty("items").GetArrayLength());
        Assert.Equal("music-lovers", found.GetProperty("items")[0].GetProperty("slug").GetString());
        Assert.Equal(1, found.GetProperty("items")[0].GetProperty("member_count").GetInt32());

        var none = await (await bob.GetAsync("/api/chat/rooms/discover/?q=zzz"))
            .Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(0, none.GetProperty("items").GetArrayLength());

        // Join returns the room item; joining again is idempotent (no duplicate member).
        var join1 = await bob.PostAsync("/api/chat/rooms/music-lovers/join/", null);
        Assert.Equal(HttpStatusCode.OK, join1.StatusCode);
        var joinBody = await join1.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("music-lovers", joinBody.GetProperty("room").GetProperty("slug").GetString());
        Assert.Equal(2, joinBody.GetProperty("room").GetProperty("member_count").GetInt32());

        var join2 = await bob.PostAsync("/api/chat/rooms/music-lovers/join/", null);
        Assert.Equal(HttpStatusCode.OK, join2.StatusCode);

        var members = await (await bob.GetAsync("/api/chat/rooms/music-lovers/members/"))
            .Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(2, members.GetProperty("items").GetArrayLength());

        // Joined rooms no longer appear in discover.
        var after = await (await bob.GetAsync("/api/chat/rooms/discover/?q=music"))
            .Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(0, after.GetProperty("items").GetArrayLength());

        // Private rooms cannot be joined via discover/join (404, existence not leaked).
        var secret = await bob.PostAsync("/api/chat/rooms/secret-club/join/", null);
        Assert.Equal(HttpStatusCode.NotFound, secret.StatusCode);
    }

    [Fact]
    public async Task Members_OwnerFirst_Pagination_AndOwnerLeaveTransfers()
    {
        await IntegrationHelpers.RegisterAndLoginAsync(_factory, "alice", "a@x.com", "secret123");
        await IntegrationHelpers.RegisterAndLoginAsync(_factory, "bob", "b@x.com", "secret123");
        await IntegrationHelpers.RegisterAndLoginAsync(_factory, "charlie", "c@x.com", "secret123");
        var alice = await ClientForAsync("alice");
        var bob = await ClientForAsync("bob");

        await alice.PostAsJsonAsync("/api/chat/rooms/", new { name = "Team", members = new[] { "bob", "charlie" } });

        var page1 = await (await alice.GetAsync("/api/chat/rooms/team/members/?limit=2"))
            .Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("alice", page1.GetProperty("items")[0].GetProperty("username").GetString());
        Assert.Equal("owner", page1.GetProperty("items")[0].GetProperty("role").GetString());
        var cursor = page1.GetProperty("next_cursor").GetString();
        Assert.False(string.IsNullOrEmpty(cursor));

        var page2 = await (await alice.GetAsync($"/api/chat/rooms/team/members/?limit=2&cursor={Uri.EscapeDataString(cursor!)}"))
            .Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(1, page2.GetProperty("items").GetArrayLength());
        Assert.Equal(JsonValueKind.Null, page2.GetProperty("next_cursor").ValueKind);

        // Owner leaves -> ownership transfers to the earliest-joined member.
        var leave = await alice.PostAsync("/api/chat/rooms/team/leave/", null);
        Assert.Equal(HttpStatusCode.NoContent, leave.StatusCode);

        var members = await (await bob.GetAsync("/api/chat/rooms/team/members/"))
            .Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(2, members.GetProperty("items").GetArrayLength());
        Assert.Equal("bob", members.GetProperty("items")[0].GetProperty("username").GetString());
        Assert.Equal("owner", members.GetProperty("items")[0].GetProperty("role").GetString());

        // The new owner can delete the room.
        var del = await bob.DeleteAsync("/api/chat/rooms/team/");
        Assert.Equal(HttpStatusCode.NoContent, del.StatusCode);
    }

    [Fact]
    public async Task DeleteMessage_RecomputesLastMessagePreview()
    {
        var (_, aliceId, _) = await IntegrationHelpers.RegisterAndLoginAsync(_factory, "alice", "a@x.com", "secret123");
        var alice = await ClientForAsync("alice");

        var room = await (await alice.PostAsJsonAsync("/api/chat/rooms/", new { name = "Diary" }))
            .Content.ReadFromJsonAsync<JsonElement>();
        var roomId = room.GetProperty("id").GetInt64();
        var ts = DateTime.UtcNow;
        var msg1 = await SeedMessageAsync(roomId, aliceId, "first note", ts);
        var msg2 = await SeedMessageAsync(roomId, aliceId, "second note", ts.AddMinutes(1));

        var del2 = await alice.DeleteAsync($"/api/chat/messages/{msg2}?forEveryone=true");
        Assert.Equal(HttpStatusCode.OK, del2.StatusCode);

        var preview = await (await alice.GetAsync("/api/chat/rooms/preview/"))
            .Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(msg1, preview.GetProperty("items")[0].GetProperty("last_message").GetProperty("id").GetInt64());

        await alice.DeleteAsync($"/api/chat/messages/{msg1}?forEveryone=true");
        var preview2 = await (await alice.GetAsync("/api/chat/rooms/preview/"))
            .Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(JsonValueKind.Null, preview2.GetProperty("items")[0].GetProperty("last_message").ValueKind);
        Assert.Equal(JsonValueKind.Null, preview2.GetProperty("items")[0].GetProperty("last_message_at").ValueKind);
    }

    [Fact]
    public async Task DirectRoom_PreviewShowsPeer_AndPatchRejected()
    {
        await IntegrationHelpers.RegisterAndLoginAsync(_factory, "alice", "a@x.com", "secret123");
        await IntegrationHelpers.RegisterAndLoginAsync(_factory, "bob", "b@x.com", "secret123");
        var alice = await ClientForAsync("alice");
        var bob = await ClientForAsync("bob");

        var created = await alice.PostAsJsonAsync("/api/chat/rooms/", new { members = new[] { "bob" } });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var slug = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("slug").GetString();

        var alicePreview = await (await alice.GetAsync("/api/chat/rooms/preview/"))
            .Content.ReadFromJsonAsync<JsonElement>();
        var item = alicePreview.GetProperty("items")[0];
        Assert.Equal("direct", item.GetProperty("type").GetString());
        Assert.Equal("bob", item.GetProperty("name").GetString());
        Assert.Equal("bob", item.GetProperty("peer").GetProperty("username").GetString());

        var bobPreview = await (await bob.GetAsync("/api/chat/rooms/preview/"))
            .Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("alice", bobPreview.GetProperty("items")[0].GetProperty("peer").GetProperty("username").GetString());

        var patch = await alice.PatchAsJsonAsync($"/api/chat/rooms/{slug}/", new { name = "Nope" });
        Assert.Equal(HttpStatusCode.BadRequest, patch.StatusCode);
    }
}
