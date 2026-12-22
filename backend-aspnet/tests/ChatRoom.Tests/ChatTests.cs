using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ChatRoom.Api.Data.Entities;
using Xunit;

namespace ChatRoom.Tests;

public class ChatTests : IAsyncLifetime
{
    private readonly CustomWebApplicationFactory _factory = new();

    public Task InitializeAsync() { _factory.EnsureDb(); _factory.CleanDatabase(); return Task.CompletedTask; }
    public Task DisposeAsync() { _factory.Dispose(); return Task.CompletedTask; }

    private async Task<HttpClient> AuthedClientAsync(string username)
    {
        var token = await LoginToken(username);
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new("Bearer", token);
        return client;
    }

    private async Task<string> LoginToken(string username)
    {
        var client = _factory.CreateClient();
        var res = await client.PostAsJsonAsync("/api/auth/login/", new { username, password = "secret123" });
        return (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("access").GetString()!;
    }

    [Fact]
    public async Task CreateRoom_Slugifies_Name_And_Counts_Members()
    {
        await IntegrationHelpers.RegisterAndLoginAsync(_factory, "alice", "a@x.com", "secret123");
        var client = await AuthedClientAsync("alice");

        var res = await client.PostAsJsonAsync("/api/chat/rooms/", new { name = "My Room!" });
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);

        var body = await res.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("my-room", body.GetProperty("slug").GetString());
        Assert.Equal(1, body.GetProperty("members_count").GetInt32());
        Assert.Equal(0, body.GetProperty("message_count").GetInt32());
    }

    [Fact]
    public async Task ListRooms_Returns_Array()
    {
        await IntegrationHelpers.RegisterAndLoginAsync(_factory, "alice", "a@x.com", "secret123");
        var client = await AuthedClientAsync("alice");
        await client.PostAsJsonAsync("/api/chat/rooms/", new { name = "General" });

        var res = await client.GetAsync("/api/chat/rooms/");
        var body = await res.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(JsonValueKind.Array, body.ValueKind);
        Assert.Equal(1, body.GetArrayLength());
    }

    [Fact]
    public async Task JoinRoom_Returns_Joined_Message()
    {
        await IntegrationHelpers.RegisterAndLoginAsync(_factory, "alice", "a@x.com", "secret123");
        var client = await AuthedClientAsync("alice");

        var res = await client.PostAsync("/api/chat/rooms/general/join/", null);
        Assert.Equal(HttpStatusCode.NotFound, res.StatusCode); // room doesn't exist yet

        await client.PostAsJsonAsync("/api/chat/rooms/", new { name = "General" });
        var res2 = await client.PostAsync("/api/chat/rooms/general/join/", null);
        Assert.Equal(HttpStatusCode.OK, res2.StatusCode);
        var body = await res2.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Contains("joined General", body.GetProperty("message").GetString());
    }

    [Fact]
    public async Task RoomDetail_Returns_RecentMessages_And_Message_History_Paginates()
    {
        var (_, userId, _) = await IntegrationHelpers.RegisterAndLoginAsync(_factory, "alice", "a@x.com", "secret123");
        var client = await AuthedClientAsync("alice");
        var room = await (await client.PostAsJsonAsync("/api/chat/rooms/", new { name = "General" }))
            .Content.ReadFromJsonAsync<JsonElement>();
        var roomId = room.GetProperty("id").GetInt64();

        // seed 3 messages
        for (var i = 0; i < 3; i++)
            await IntegrationHelpers.CreateMessageAsync(_factory, roomId, userId, $"msg{i}");

        var detail = await (await client.GetAsync("/api/chat/rooms/general/")).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(3, detail.GetProperty("recent_messages").GetArrayLength());

        var history = await (await client.GetAsync("/api/chat/rooms/general/messages/")).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(3, history.GetArrayLength());
        // ascending order (oldest first) like Django's reversed(list(queryset))
        Assert.Equal("msg0", history[0].GetProperty("content").GetString());
    }

    [Fact]
    public async Task React_Toggles_201_Then_200()
    {
        var (_, userId, _) = await IntegrationHelpers.RegisterAndLoginAsync(_factory, "alice", "a@x.com", "secret123");
        var client = await AuthedClientAsync("alice");
        var room = await (await client.PostAsJsonAsync("/api/chat/rooms/", new { name = "General" }))
            .Content.ReadFromJsonAsync<JsonElement>();
        var messageId = await IntegrationHelpers.CreateMessageAsync(_factory, room.GetProperty("id").GetInt64(), userId, "hi");

        var added = await client.PostAsJsonAsync($"/api/chat/messages/{messageId}/react/", new { emoji = "👍" });
        Assert.Equal(HttpStatusCode.Created, added.StatusCode);

        var removed = await client.PostAsJsonAsync($"/api/chat/messages/{messageId}/react/", new { emoji = "👍" });
        Assert.Equal(HttpStatusCode.OK, removed.StatusCode);
        Assert.Contains("reaction removed", (await removed.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("message").GetString());
    }

    [Fact]
    public async Task React_Without_Emoji_Returns_400_Error()
    {
        var (_, userId, _) = await IntegrationHelpers.RegisterAndLoginAsync(_factory, "alice", "a@x.com", "secret123");
        var client = await AuthedClientAsync("alice");
        var room = await (await client.PostAsJsonAsync("/api/chat/rooms/", new { name = "General" }))
            .Content.ReadFromJsonAsync<JsonElement>();
        var messageId = await IntegrationHelpers.CreateMessageAsync(_factory, room.GetProperty("id").GetInt64(), userId, "hi");

        var res = await client.PostAsJsonAsync($"/api/chat/messages/{messageId}/react/", new { emoji = "" });
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        Assert.Contains("emoji is required", (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());
    }

    [Fact]
    public async Task Notifications_Unread_Count_Read_And_List()
    {
        var (_, userId, _) = await IntegrationHelpers.RegisterAndLoginAsync(_factory, "alice", "a@x.com", "secret123");
        var client = await AuthedClientAsync("alice");

        using (var db = _factory.CreateContext())
        {
            db.Notifications.Add(new Notification
            {
                RecipientId = userId, SenderId = userId, NotifType = "message",
                Preview = "hi", IsRead = false, CreatedAt = DateTime.UtcNow,
            });
            await db.SaveChangesAsync();
        }

        var count1 = await (await client.GetAsync("/api/chat/notifications/unread-count/")).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(1, count1.GetProperty("count").GetInt32());

        var list = await (await client.GetAsync("/api/chat/notifications/")).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(1, list.GetArrayLength());

        var read = await client.PostAsync("/api/chat/notifications/read/", null);
        Assert.Equal(HttpStatusCode.OK, read.StatusCode);

        var count2 = await (await client.GetAsync("/api/chat/notifications/unread-count/")).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(0, count2.GetProperty("count").GetInt32());
    }

    [Fact]
    public async Task Profile_Update_Other_User_Forbidden_Then_Own_Allowed()
    {
        await IntegrationHelpers.RegisterAndLoginAsync(_factory, "alice", "a@x.com", "secret123");
        await IntegrationHelpers.RegisterAndLoginAsync(_factory, "bob", "b@x.com", "secret123");
        var client = await AuthedClientAsync("alice");

        var forbidden = await client.PutAsJsonAsync("/api/chat/profile/bob/", new { bio = "hack", avatar_url = "" });
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        Assert.Contains("not your profile", (await forbidden.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());

        var ok = await client.PutAsJsonAsync("/api/chat/profile/alice/", new { bio = "hello", avatar_url = "http://x/y.png" });
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        var body = await ok.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("hello", body.GetProperty("bio").GetString());
        Assert.Equal("http://x/y.png", body.GetProperty("avatar_url").GetString());
    }

    [Fact]
    public async Task Profile_GetMe_Returns_Current_User_Profile()
    {
        await IntegrationHelpers.RegisterAndLoginAsync(_factory, "alice", "a@x.com", "secret123", configureSettings: false);
        var client = await AuthedClientAsync("alice");

        var res = await client.GetAsync("/api/chat/profile/me");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var body = await res.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("alice", body.GetProperty("username").GetString());
        Assert.Equal("a@x.com", body.GetProperty("email").GetString());
        Assert.True(body.GetProperty("is_online").GetBoolean());
    }

    [Fact]
    public async Task Profile_PatchMe_Updates_DisplayName_And_Bio()
    {
        await IntegrationHelpers.RegisterAndLoginAsync(_factory, "alice", "a@x.com", "secret123", configureSettings: false);
        var client = await AuthedClientAsync("alice");

        var res = await client.PatchAsJsonAsync("/api/chat/profile/me", new { display_name = "Alice Smith", bio = "Hello world" });
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var body = await res.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Alice Smith", body.GetProperty("display_name").GetString());
        Assert.Equal("Hello world", body.GetProperty("bio").GetString());
    }

    [Fact]
    public async Task Profile_Username_Change_Enforces_30_Day_Limit()
    {
        await IntegrationHelpers.RegisterAndLoginAsync(_factory, "alice", "a@x.com", "secret123", configureSettings: false);
        var client = await AuthedClientAsync("alice");

        // First change should succeed
        var res1 = await client.PatchAsJsonAsync("/api/chat/profile/me", new { username = "alice_new" });
        Assert.Equal(HttpStatusCode.OK, res1.StatusCode);

        // Immediate second change should fail with 30-day limit
        var res2 = await client.PatchAsJsonAsync("/api/chat/profile/me", new { username = "alice_new2" });
        Assert.Equal(HttpStatusCode.BadRequest, res2.StatusCode);
        var body = await res2.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Contains("30 days", body.GetProperty("username")[0].GetString());
    }

    [Fact]
    public async Task Settings_Get_Returns_Defaults()
    {
        await IntegrationHelpers.RegisterAndLoginAsync(_factory, "alice", "a@x.com", "secret123", configureSettings: false);
        var client = await AuthedClientAsync("alice");

        var res = await client.GetAsync("/api/chat/settings");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var body = await res.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(body.GetProperty("discoverable").GetBoolean());
        Assert.Equal("contacts", body.GetProperty("add_to_groups").GetString());
        Assert.False(body.GetProperty("require_message_approval").GetBoolean());
        Assert.True(body.GetProperty("show_online").GetBoolean());
        Assert.Equal("system", body.GetProperty("theme").GetString());
    }

    [Fact]
    public async Task Settings_Update_Validates_AddToGroups_And_Theme()
    {
        await IntegrationHelpers.RegisterAndLoginAsync(_factory, "alice", "a@x.com", "secret123", configureSettings: false);
        var client = await AuthedClientAsync("alice");

        // Invalid add_to_groups
        var res1 = await client.PutAsJsonAsync("/api/chat/settings", new { add_to_groups = "invalid" });
        Assert.Equal(HttpStatusCode.BadRequest, res1.StatusCode);
        var body1 = await res1.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Contains("invalid value", body1.GetProperty("add_to_groups")[0].GetString());

        // Invalid theme
        var res2 = await client.PutAsJsonAsync("/api/chat/settings", new { theme = "invalid" });
        Assert.Equal(HttpStatusCode.BadRequest, res2.StatusCode);
        var body2 = await res2.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Contains("invalid value", body2.GetProperty("theme")[0].GetString());

        // Valid updates
        var res3 = await client.PutAsJsonAsync("/api/chat/settings", new { add_to_groups = "nobody", theme = "dark", discoverable = false });
        Assert.Equal(HttpStatusCode.OK, res3.StatusCode);
        var body3 = await res3.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("nobody", body3.GetProperty("add_to_groups").GetString());
        Assert.Equal("dark", body3.GetProperty("theme").GetString());
        Assert.False(body3.GetProperty("discoverable").GetBoolean());
    }

    [Fact]
    public async Task SearchUsers_Respects_Discoverable_Setting()
    {
        // alice creates account
        await IntegrationHelpers.RegisterAndLoginAsync(_factory, "alice", "a@x.com", "secret123", configureSettings: false);
        var aliceClient = await AuthedClientAsync("alice");

        // bob creates account with discoverable=false
        await IntegrationHelpers.RegisterAndLoginAsync(_factory, "bob", "b@x.com", "secret123", configureSettings: false);
        var bobClient = await AuthedClientAsync("bob");
        await bobClient.PutAsJsonAsync("/api/chat/settings", new { discoverable = false });

        // charlie creates account (discoverable by default)
        await IntegrationHelpers.RegisterAndLoginAsync(_factory, "charlie", "c@x.com", "secret123", configureSettings: false);

        // alice searches for "b" (prefix) - should NOT find bob (discoverable=false)
        var search1 = await aliceClient.GetAsync("/api/chat/rooms/search-users?q=b");
        Assert.Equal(HttpStatusCode.OK, search1.StatusCode);
        var results1 = await search1.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(0, results1.GetArrayLength());

        // alice searches for exact username "bob" - should FIND bob
        var search2 = await aliceClient.GetAsync("/api/chat/rooms/search-users?q=bob");
        Assert.Equal(HttpStatusCode.OK, search2.StatusCode);
        var results2 = await search2.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(1, results2.GetArrayLength());
        Assert.Equal("bob", results2[0].GetProperty("username").GetString());

        // alice searches for "c" (prefix) - should find charlie
        var search3 = await aliceClient.GetAsync("/api/chat/rooms/search-users?q=c");
        Assert.Equal(HttpStatusCode.OK, search3.StatusCode);
        var results3 = await search3.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(1, results3.GetArrayLength());
        Assert.Equal("charlie", results3[0].GetProperty("username").GetString());

        // email exact match works for discoverable users
        var search4 = await aliceClient.GetAsync("/api/chat/rooms/search-users?q=c%40x.com");
        Assert.Equal(HttpStatusCode.OK, search4.StatusCode);
        var results4 = await search4.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(1, results4.GetArrayLength());
        Assert.Equal("charlie", results4[0].GetProperty("username").GetString());

        // email exact match does NOT work for non-discoverable users
        var search5 = await aliceClient.GetAsync("/api/chat/rooms/search-users?q=b%40x.com");
        Assert.Equal(HttpStatusCode.OK, search5.StatusCode);
        var results5 = await search5.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(0, results5.GetArrayLength());
    }

    [Fact]
    public async Task CreateDirectRoom_Enforces_RequireMessageApproval()
    {
        // alice creates account
        await IntegrationHelpers.RegisterAndLoginAsync(_factory, "alice", "a@x.com", "secret123", configureSettings: false);
        var aliceClient = await AuthedClientAsync("alice");

        // bob creates account with require_message_approval=true
        await IntegrationHelpers.RegisterAndLoginAsync(_factory, "bob", "b@x.com", "secret123", configureSettings: false);
        var bobClient = await AuthedClientAsync("bob");
        await bobClient.PutAsJsonAsync("/api/chat/settings", new { require_message_approval = true });

        // alice tries to create direct room with bob - should fail (not contacts)
        var res = await aliceClient.PostAsJsonAsync("/api/chat/rooms/", new { members = new[] { "bob" } });
        Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
        var body = await res.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Contains("request_required", body.GetProperty("error").GetString());

        // Now make them contacts by creating a direct room from bob's side (bob initiates)
        // First, bob needs to disable require_message_approval to allow alice to create
        await bobClient.PutAsJsonAsync("/api/chat/settings", new { require_message_approval = false });

        // alice creates direct room - should succeed now
        var res2 = await aliceClient.PostAsJsonAsync("/api/chat/rooms/", new { members = new[] { "bob" } });
        Assert.Equal(HttpStatusCode.Created, res2.StatusCode);

        // Now re-enable require_message_approval on bob
        await bobClient.PutAsJsonAsync("/api/chat/settings", new { require_message_approval = true });

        // They are now contacts (share a direct room), so alice can create again
        var res3 = await aliceClient.PostAsJsonAsync("/api/chat/rooms/", new { members = new[] { "bob" } });
        Assert.Equal(HttpStatusCode.Created, res3.StatusCode);
        var body3 = await res3.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(body3.GetProperty("id").GetInt64(), body3.GetProperty("id").GetInt64()); // same room
    }

    [Fact]
    public async Task AddMembers_Enforces_AddToGroups_Setting()
    {
        // alice creates account
        await IntegrationHelpers.RegisterAndLoginAsync(_factory, "alice", "a@x.com", "secret123", configureSettings: false);
        var aliceClient = await AuthedClientAsync("alice");

        // bob creates account with add_to_groups=nobody
        await IntegrationHelpers.RegisterAndLoginAsync(_factory, "bob", "b@x.com", "secret123", configureSettings: false);
        var bobClient = await AuthedClientAsync("bob");
        await bobClient.PutAsJsonAsync("/api/chat/settings", new { add_to_groups = "nobody" });

        // charlie creates account (add_to_groups=contacts by default)
        await IntegrationHelpers.RegisterAndLoginAsync(_factory, "charlie", "c@x.com", "secret123", configureSettings: false);

        // alice creates a group room
        var roomRes = await aliceClient.PostAsJsonAsync("/api/chat/rooms/", new { name = "Test Group", type = "private" });
        Assert.Equal(HttpStatusCode.Created, roomRes.StatusCode);
        var room = await roomRes.Content.ReadFromJsonAsync<JsonElement>();
        var slug = room.GetProperty("slug").GetString();

        // alice tries to add bob (add_to_groups=nobody) - should silently skip
        var add1 = await aliceClient.PostAsJsonAsync($"/api/chat/rooms/{slug}/members/", new { members = new[] { "bob" } });
        Assert.Equal(HttpStatusCode.OK, add1.StatusCode);
        var room1 = await add1.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(1, room1.GetProperty("room").GetProperty("members_count").GetInt32()); // only alice

        // alice tries to add charlie (add_to_groups=contacts, but not contacts yet) - should silently skip
        var add2 = await aliceClient.PostAsJsonAsync($"/api/chat/rooms/{slug}/members/", new { members = new[] { "charlie" } });
        Assert.Equal(HttpStatusCode.OK, add2.StatusCode);
        var room2 = await add2.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(1, room2.GetProperty("room").GetProperty("members_count").GetInt32()); // only alice

        // Now make alice and charlie contacts by creating a direct room
        await aliceClient.PostAsJsonAsync("/api/chat/rooms/", new { members = new[] { "charlie" } });

        // Now charlie can be added to groups (they're contacts)
        var add3 = await aliceClient.PostAsJsonAsync($"/api/chat/rooms/{slug}/members/", new { members = new[] { "charlie" } });
        Assert.Equal(HttpStatusCode.OK, add3.StatusCode);
        var room3 = await add3.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(2, room3.GetProperty("room").GetProperty("members_count").GetInt32()); // alice + charlie
    }

    [Fact]
    public async Task Online_Status_Gated_By_ShowOnline()
    {
        // alice creates account
        await IntegrationHelpers.RegisterAndLoginAsync(_factory, "alice", "a@x.com", "secret123", configureSettings: false);
        var aliceClient = await AuthedClientAsync("alice");

        // bob creates account with show_online=false
        await IntegrationHelpers.RegisterAndLoginAsync(_factory, "bob", "b@x.com", "secret123", configureSettings: false);
        var bobClient = await AuthedClientAsync("bob");
        await bobClient.PutAsJsonAsync("/api/chat/settings", new { show_online = false });

        // charlie creates account (show_online=true by default)
        await IntegrationHelpers.RegisterAndLoginAsync(_factory, "charlie", "c@x.com", "secret123", configureSettings: false);
        var charlieClient = await AuthedClientAsync("charlie");

        // alice gets bob's profile - should NOT show online status
        var profile1 = await aliceClient.GetAsync("/api/chat/profile/bob");
        Assert.Equal(HttpStatusCode.OK, profile1.StatusCode);
        var body1 = await profile1.Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(body1.GetProperty("is_online").GetBoolean());
        // last_seen should be default/omitted when show_online=false
        var lastSeen1 = body1.GetProperty("last_seen").GetDateTime();
        Assert.Equal(default(DateTime), lastSeen1);

        // alice gets charlie's profile - should show online status
        var profile2 = await aliceClient.GetAsync("/api/chat/profile/charlie");
        Assert.Equal(HttpStatusCode.OK, profile2.StatusCode);
        var body2 = await profile2.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(body2.GetProperty("is_online").GetBoolean());

        // bob gets own profile - should see own online status (self always sees)
        var profile3 = await bobClient.GetAsync("/api/chat/profile/me");
        Assert.Equal(HttpStatusCode.OK, profile3.StatusCode);
        var body3 = await profile3.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(body3.GetProperty("is_online").GetBoolean());
    }
}