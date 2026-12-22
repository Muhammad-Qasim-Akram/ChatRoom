using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ChatRoom.Api.Data;
using ChatRoom.Api.Data.Entities;
using ChatRoom.Api.Files;
using ChatRoom.Api.Realtime;
using ChatRoom.Api.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Xunit;

namespace ChatRoom.Tests;

// Captures room-group broadcasts for service-level assertions.
public sealed class CapturingRoomConnectionManager : IRoomConnectionManager
{
    public List<(string Group, string Json)> Broadcasts { get; } = new();
    public Task AddAsync(string group, RoomConnection connection, CancellationToken ct) => Task.CompletedTask;
    public Task RemoveAsync(string group, RoomConnection connection, CancellationToken ct) => Task.CompletedTask;
    public Task BroadcastAsync(string group, string json, CancellationToken ct)
    {
        Broadcasts.Add((group, json));
        return Task.CompletedTask;
    }
    public Task SendToUsersInGroupAsync(string group, IEnumerable<long> userIds, string json, CancellationToken ct)
    {
        Broadcasts.Add((group, json));
        return Task.CompletedTask;
    }
    public Task CloseAllForUserAsync(long userId, CancellationToken ct) => Task.CompletedTask;
    public Task CloseAllForUserExceptAsync(long userId, string? exceptClientId, CancellationToken ct) => Task.CompletedTask;
    public Task CloseAllForUserFamilyAsync(long userId, string familyId, CancellationToken ct) => Task.CompletedTask;
}

// Step 3 review item 1: messages_read only when the reader allows read receipts.
public class MarkReadReceiptsTests
{
    private static async Task<(RoomsService svc, CapturingRoomConnectionManager rooms, long aliceId, long msgId)> SeedAsync(bool readReceipts)
    {
        var (db, _) = await TestDb.NewAsync();
        var alice = new User { Username = "alice", NormalizedUsername = "alice", Email = "alice@test.com", NormalizedEmail = "alice@test.com", Password = "x", DateJoined = DateTime.UtcNow, IsActive = true };
        var bob = new User { Username = "bob", NormalizedUsername = "bob", Email = "bob@test.com", NormalizedEmail = "bob@test.com", Password = "x", DateJoined = DateTime.UtcNow, IsActive = true };
        db.Users.AddRange(alice, bob);
        await db.SaveChangesAsync();
        db.UserSettings.Add(new UserSettings { UserId = alice.Id, ReadReceipts = readReceipts, UpdatedAt = DateTime.UtcNow });
        var room = new Room { Name = "General", Slug = "general", CreatedAt = DateTime.UtcNow, RoomType = RoomTypes.Public, CreatedBy = alice.Id };
        room.RoomMembers.Add(new RoomMember { User = alice, Role = RoomRoles.Owner, JoinedAt = DateTime.UtcNow });
        room.RoomMembers.Add(new RoomMember { User = bob, Role = RoomRoles.Member, JoinedAt = DateTime.UtcNow });
        db.Rooms.Add(room);
        await db.SaveChangesAsync();
        var msg = new Message { RoomId = room.Id, SenderId = bob.Id, Content = "hi alice", Timestamp = DateTime.UtcNow };
        db.Messages.Add(msg);
        await db.SaveChangesAsync();
        room.LastMessageId = msg.Id;
        room.LastMessageAt = msg.Timestamp;
        await db.SaveChangesAsync();

        var rooms = new CapturingRoomConnectionManager();
        var svc = new RoomsService(db, new RoomAccessService(db), new WebSocketUserConnectionManager(), new PrivacyPolicy(db), rooms, Options.Create(new RoomsOptions()), new ThumbnailService(new FakeFileStorage()));
        return (svc, rooms, alice.Id, msg.Id);
    }

    [Fact]
    public async Task MarkRead_ReadReceiptsTrue_BroadcastsMessagesRead()
    {
        var (svc, rooms, aliceId, msgId) = await SeedAsync(readReceipts: true);
        var res = await svc.MarkReadAsync(aliceId, "general", msgId, CancellationToken.None);
        Assert.NotNull(res);
        Assert.Equal(0, res!.UnreadCount);
        Assert.Contains(rooms.Broadcasts, b => b.Group == "chat_general" && b.Json.Contains("\"type\":\"messages_read\""));
    }

    [Fact]
    public async Task MarkRead_ReadReceiptsFalse_DoesNotBroadcast()
    {
        var (svc, rooms, aliceId, msgId) = await SeedAsync(readReceipts: false);
        var res = await svc.MarkReadAsync(aliceId, "general", msgId, CancellationToken.None);
        Assert.NotNull(res);
        Assert.Equal(0, res!.UnreadCount); // pointer still advances; only the frame is suppressed
        Assert.DoesNotContain(rooms.Broadcasts, b => b.Json.Contains("messages_read"));
    }
}

// Step 3 review item 5: preview/unread uses a constant number of DB commands
// whether the page has 5 or 50 rooms.
public class PreviewQueryCountTests
{
    // Counts executed SQL commands via EF Core's Database.Command logging.
    private sealed class CountingLoggerProvider : ILoggerProvider
    {
        public int Count;
        public ILogger CreateLogger(string categoryName) => new CountingLogger(this, categoryName);
        public void Dispose() { }

        private sealed class CountingLogger(ILoggerProvider parent, string category) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => true;
            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                if (category.StartsWith("Microsoft.EntityFrameworkCore.Database.Command")
                    && formatter(state, exception).StartsWith("Executed DbCommand"))
                {
                    ((CountingLoggerProvider)parent).Count++;
                }
            }
        }
    }

    [Fact]
    public async Task ListWithPreview_ConstantQueryCount_For5Vs50Rooms()
    {
        var conn = new SqliteConnection("DataSource=:memory:");
        conn.Open();
        var counter = new CountingLoggerProvider();
        var loggerFactory = LoggerFactory.Create(b => b.AddProvider(counter).SetMinimumLevel(LogLevel.Information));
        var opts = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(conn)
            .UseLoggerFactory(loggerFactory)
            .Options;
        var db = new AppDbContext(opts);
        await db.Database.EnsureCreatedAsync();

        var alice = new User { Username = "alice", NormalizedUsername = "alice", Email = "alice@test.com", NormalizedEmail = "alice@test.com", Password = "x", DateJoined = DateTime.UtcNow, IsActive = true };
        var other = new User { Username = "other", NormalizedUsername = "other", Email = "other@test.com", NormalizedEmail = "other@test.com", Password = "x", DateJoined = DateTime.UtcNow, IsActive = true };
        db.Users.AddRange(alice, other);
        await db.SaveChangesAsync();
        db.UserSettings.Add(new UserSettings { UserId = alice.Id, RobotEnabled = false });
        await db.SaveChangesAsync();

        var seq = 0;
        async Task SeedRoomsAsync(int n)
        {
            for (var i = 0; i < n; i++)
            {
                seq++;
                var room = new Room
                {
                    Name = $"room-{seq}", Slug = $"room-{seq}",
                    CreatedAt = DateTime.UtcNow.AddMinutes(seq),
                    RoomType = RoomTypes.Public, CreatedBy = alice.Id,
                };
                room.RoomMembers.Add(new RoomMember { UserId = alice.Id, Role = RoomRoles.Owner, JoinedAt = DateTime.UtcNow });
                room.RoomMembers.Add(new RoomMember { UserId = other.Id, Role = RoomRoles.Member, JoinedAt = DateTime.UtcNow });
                db.Rooms.Add(room);
                await db.SaveChangesAsync();
                for (var k = 0; k < 3; k++)
                {
                    var m = new Message { RoomId = room.Id, SenderId = other.Id, Content = $"m{seq}-{k}", Timestamp = DateTime.UtcNow.AddMinutes(seq) };
                    db.Messages.Add(m);
                    await db.SaveChangesAsync();
                    room.LastMessageId = m.Id;
                    room.LastMessageAt = m.Timestamp;
                    await db.SaveChangesAsync();
                }
            }
        }

        var svc = new RoomsService(db, new RoomAccessService(db), new WebSocketUserConnectionManager(), new PrivacyPolicy(db), new WebSocketRoomConnectionManager(), Options.Create(new RoomsOptions()), new ThumbnailService(new FakeFileStorage()));

        await SeedRoomsAsync(5);
        counter.Count = 0;
        db.ChangeTracker.Clear();
        var five = await svc.ListWithPreviewAsync(alice.Id, null, 50, CancellationToken.None);
        var count5 = counter.Count;
        Assert.Equal(5, five.Items.Count);
        Assert.All(five.Items, item => Assert.Equal(3, item.UnreadCount));

        await SeedRoomsAsync(45);
        counter.Count = 0;
        db.ChangeTracker.Clear();
        var fifty = await svc.ListWithPreviewAsync(alice.Id, null, 50, CancellationToken.None);
        var count50 = counter.Count;
        Assert.Equal(50, fifty.Items.Count);

        Assert.True(count5 > 0);
        Assert.Equal(count5, count50);
    }
}

// Integration tests: room_activity frames, member visibility, datetime-Z,
// auth error bodies, and Step 2 matrix cells not covered by ChatTests.
public class Step3ReviewIntegrationTests : IAsyncLifetime
{
    private readonly CustomWebApplicationFactory _factory = new();

    public Task InitializeAsync() { _factory.EnsureDb(); _factory.CleanDatabase(); return Task.CompletedTask; }
    public Task DisposeAsync() { _factory.Dispose(); return Task.CompletedTask; }

    private HttpClient Authed(string token)
    {
        var c = _factory.CreateClient();
        c.DefaultRequestHeaders.Authorization = new("Bearer", token);
        return c;
    }

    private static string ExtractToken(string html)
    {
        var idx = html.IndexOf("#token=");
        if (idx < 0) return "";
        var start = idx + 7;
        var end = html.IndexOf('"', start);
        if (end < 0) end = html.Length;
        return html[start..end];
    }

    private string LastEmailTokenTo(string email) =>
        ExtractToken(_factory.EmailSender.SentEmails.Last(e => e.ToEmail == email).HtmlBody);

    [Fact]
    public async Task RoomActivity_SentToEveryMemberUserSocket_WithLastMessageAndUnread()
    {
        var (aliceTok, _, _) = await IntegrationHelpers.RegisterAndLoginAsync(_factory, "alice", "a@x.com", "secret123");
        var (bobTok, _, _) = await IntegrationHelpers.RegisterAndLoginAsync(_factory, "bob", "b@x.com", "secret123");
        var alice = Authed(aliceTok);

        var created = await alice.PostAsJsonAsync("/api/chat/rooms/", new { members = new[] { "bob" } });
        created.EnsureSuccessStatusCode();
        var slug = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("slug").GetString()!;

        async Task<System.Net.WebSockets.WebSocket> ConnectUserSocket(string token, string clientId)
        {
            var wsClient = _factory.Server.CreateWebSocketClient();
            return await wsClient.ConnectAsync(
                new Uri($"ws://localhost/ws/user/?token={Uri.EscapeDataString(token)}&client_id={clientId}"),
                CancellationToken.None);
        }

        using var aliceUserSocket = await ConnectUserSocket(aliceTok, "alice-dev");
        using var bobUserSocket = await ConnectUserSocket(bobTok, "bob-dev");

        using var aliceChatSocket = await TestWebSocket.ConnectAsync(_factory.Server, $"/ws/chat/{slug}/?token={Uri.EscapeDataString(aliceTok)}");
        await TestWebSocket.SendAsync(aliceChatSocket,
            JsonSerializer.Serialize(new { type = "message", message = "hello there" }));

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var bobFrame = await TestWebSocket.ReceiveTypeAsync(bobUserSocket, "room_activity", cts.Token);
        Assert.Equal(slug, bobFrame.GetProperty("room_slug").GetString());
        Assert.Equal(1, bobFrame.GetProperty("unread_count").GetInt32());
        var last = bobFrame.GetProperty("last_message");
        Assert.Equal("hello there", last.GetProperty("preview").GetString());
        Assert.Equal("text", last.GetProperty("kind").GetString());
        Assert.Equal("alice", last.GetProperty("sender_username").GetString());
        Assert.EndsWith("Z", last.GetProperty("created_at").GetString());

        var aliceFrame = await TestWebSocket.ReceiveTypeAsync(aliceUserSocket, "room_activity", cts.Token);
        Assert.Equal(0, aliceFrame.GetProperty("unread_count").GetInt32());
        Assert.Equal(slug, aliceFrame.GetProperty("room_slug").GetString());
    }

    [Fact]
    public async Task NonDiscoverable_HiddenFromNonMembers_ButContactsSeeThem()
    {
        await IntegrationHelpers.RegisterAndLoginAsync(_factory, "alice", "a@x.com", "secret123");
        var (bobTok, _, _) = await IntegrationHelpers.RegisterAndLoginAsync(_factory, "bob", "b@x.com", "secret123");
        await IntegrationHelpers.RegisterAndLoginAsync(_factory, "carol", "c@x.com", "secret123");
        var (daveTok, _, _) = await IntegrationHelpers.RegisterAndLoginAsync(_factory, "dave", "d@x.com", "secret123");

        var aliceLogin = _factory.CreateClient();
        var loginRes = await aliceLogin.PostAsJsonAsync("/api/auth/login/", new { username = "alice", password = "secret123" });
        var aliceTok2 = (await loginRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("access").GetString()!;
        var alice = Authed(aliceTok2);
        var bob = Authed(bobTok);
        var dave = Authed(daveTok);

        var created = await alice.PostAsJsonAsync("/api/chat/rooms/", new { name = "Clubhouse", members = new[] { "bob", "carol" } });
        created.EnsureSuccessStatusCode();

        await bob.PutAsJsonAsync("/api/chat/settings", new { discoverable = false });

        // Outsider (dave) via discover previews: bob hidden, alice+carol visible.
        var discover = await (await dave.GetAsync("/api/chat/rooms/discover/?q=clubhouse"))
            .Content.ReadFromJsonAsync<JsonElement>();
        var previews = discover.GetProperty("items")[0].GetProperty("member_previews")
            .EnumerateArray().Select(p => p.GetProperty("username").GetString()).ToList();
        Assert.DoesNotContain("bob", previews);
        Assert.Contains("alice", previews);
        Assert.Contains("carol", previews);

        // Outsider via members endpoint on the public room: bob hidden.
        var daveMembers = await (await dave.GetAsync("/api/chat/rooms/clubhouse/members/"))
            .Content.ReadFromJsonAsync<JsonElement>();
        var daveNames = daveMembers.GetProperty("items").EnumerateArray()
            .Select(m => m.GetProperty("username").GetString()).ToList();
        Assert.DoesNotContain("bob", daveNames);

        // Addendum B: even a co-member caller (alice, the room creator) does
        // NOT see bob — bob is non-discoverable and not alice's contact.
        var aliceMembers = await (await alice.GetAsync("/api/chat/rooms/clubhouse/members/"))
            .Content.ReadFromJsonAsync<JsonElement>();
        Assert.DoesNotContain("bob", aliceMembers.GetProperty("items").EnumerateArray()
            .Select(m => m.GetProperty("username").GetString()));
        Assert.Contains("alice", aliceMembers.GetProperty("items").EnumerateArray()
            .Select(m => m.GetProperty("username").GetString()));

        // member_previews in alice's own room list hides bob too.
        var alicePreview = await (await alice.GetAsync("/api/chat/rooms/preview"))
            .Content.ReadFromJsonAsync<JsonElement>();
        var club = alicePreview.GetProperty("items").EnumerateArray()
            .Single(i => i.GetProperty("slug").GetString() == "clubhouse");
        var alicePreviews = club.GetProperty("member_previews").EnumerateArray()
            .Select(p => p.GetProperty("username").GetString()).ToList();
        Assert.DoesNotContain("bob", alicePreviews);
        Assert.Contains("carol", alicePreviews);
        // member_count is a total: hiding does not change it.
        Assert.Equal(3, club.GetProperty("member_count").GetInt32());

        // Once dave is bob's contact (direct room), bob becomes visible to dave.
        var direct = await dave.PostAsJsonAsync("/api/chat/rooms/", new { members = new[] { "bob" } });
        direct.EnsureSuccessStatusCode();
        var daveMembers2 = await (await dave.GetAsync("/api/chat/rooms/clubhouse/members/"))
            .Content.ReadFromJsonAsync<JsonElement>();
        Assert.Contains("bob", daveMembers2.GetProperty("items").EnumerateArray()
            .Select(m => m.GetProperty("username").GetString()));

        // Once alice is bob's contact too, bob appears for alice as well.
        var aliceDirect = await alice.PostAsJsonAsync("/api/chat/rooms/", new { members = new[] { "bob" } });
        aliceDirect.EnsureSuccessStatusCode();
        var aliceMembers2 = await (await alice.GetAsync("/api/chat/rooms/clubhouse/members/"))
            .Content.ReadFromJsonAsync<JsonElement>();
        Assert.Contains("bob", aliceMembers2.GetProperty("items").EnumerateArray()
            .Select(m => m.GetProperty("username").GetString()));
    }

    [Fact]
    public async Task SignupValidate_ExpiresAt_SerializedWithZ()
    {
        var anon = _factory.CreateClient();
        var start = await anon.PostAsJsonAsync("/api/auth/signup/start", new { email = "ztime@x.com" });
        Assert.Equal(HttpStatusCode.OK, start.StatusCode);
        var token = LastEmailTokenTo("ztime@x.com");

        var validate = await anon.PostAsJsonAsync("/api/auth/signup/validate", new { token });
        Assert.Equal(HttpStatusCode.OK, validate.StatusCode);
        var body = await validate.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(body.GetProperty("valid").GetBoolean());
        Assert.EndsWith("Z", body.GetProperty("expires_at").GetString());
    }

    [Fact]
    public async Task ResetPassword_SuccessAndFailureBodies()
    {
        await IntegrationHelpers.RegisterAndLoginAsync(_factory, "resetme", "resetme@x.com", "secret123");
        var anon = _factory.CreateClient();

        var forgot = await anon.PostAsJsonAsync("/api/auth/forgot-password", new { email = "resetme@x.com" });
        Assert.Equal(HttpStatusCode.OK, forgot.StatusCode);
        var token = LastEmailTokenTo("resetme@x.com");
        Assert.False(string.IsNullOrEmpty(token));

        var bad = await anon.PostAsJsonAsync("/api/auth/reset-password", new { token = "not-a-real-token", new_password = "NewSecret456" });
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        var badBody = await bad.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("token_invalid", badBody.GetProperty("error").GetString());
        Assert.Equal("invalid", badBody.GetProperty("reason").GetString());

        var ok = await anon.PostAsJsonAsync("/api/auth/reset-password", new { token, new_password = "NewSecret456" });
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.Equal("password has been reset", (await ok.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("message").GetString());

        var reuse = await anon.PostAsJsonAsync("/api/auth/reset-password", new { token, new_password = "AnotherPass789" });
        Assert.Equal(HttpStatusCode.BadRequest, reuse.StatusCode);
        var reuseBody = await reuse.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("used", reuseBody.GetProperty("reason").GetString());
    }

    [Fact]
    public async Task SignupComplete_ErrorBodies()
    {
        var anon = _factory.CreateClient();

        async Task<string> StartTokenAsync(string email)
        {
            var r = await anon.PostAsJsonAsync("/api/auth/signup/start", new { email });
            Assert.Equal(HttpStatusCode.OK, r.StatusCode);
            return LastEmailTokenTo(email);
        }

        var t1 = await StartTokenAsync("one@x.com");
        var ok = await anon.PostAsJsonAsync("/api/auth/signup/complete", new { token = t1, username = "takenuser", password = "MySecret123" });
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);

        var t2 = await StartTokenAsync("two@x.com");
        var dup = await anon.PostAsJsonAsync("/api/auth/signup/complete", new { token = t2, username = "takenuser", password = "MySecret123" });
        Assert.Equal(HttpStatusCode.Conflict, dup.StatusCode);
        Assert.Equal("username_taken", (await dup.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());

        // email_taken: account with that email appears while the link is open (seeded directly).
        var t3 = await StartTokenAsync("three@x.com");
        using (var db = _factory.CreateContext())
        {
            db.Users.Add(new User
            {
                Username = "seeded", NormalizedUsername = "seeded",
                Email = "three@x.com", NormalizedEmail = "three@x.com",
                Password = "x", DateJoined = DateTime.UtcNow, IsActive = true,
            });
            await db.SaveChangesAsync();
        }
        var emailTaken = await anon.PostAsJsonAsync("/api/auth/signup/complete", new { token = t3, username = "freshuser", password = "MySecret123" });
        Assert.Equal(HttpStatusCode.Conflict, emailTaken.StatusCode);
        Assert.Equal("email_taken", (await emailTaken.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());

        var t4 = await StartTokenAsync("four@x.com");
        var weak = await anon.PostAsJsonAsync("/api/auth/signup/complete", new { token = t4, username = "freshuser2", password = "short" });
        Assert.Equal(HttpStatusCode.BadRequest, weak.StatusCode);
        var weakBody = await weak.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Contains("minimum length", weakBody.GetProperty("password")[0].GetString());
    }

    // ---- Step 2 matrix cells not covered by ChatTests ----

    [Fact]
    public async Task Matrix_AddToGroupsNobody_SkippedOnRoomCreate()
    {
        var (aliceTok, _, _) = await IntegrationHelpers.RegisterAndLoginAsync(_factory, "alice", "a@x.com", "secret123", configureSettings: false);
        var (bobTok, _, _) = await IntegrationHelpers.RegisterAndLoginAsync(_factory, "bob", "b@x.com", "secret123", configureSettings: false);
        var (carolTok, _, _) = await IntegrationHelpers.RegisterAndLoginAsync(_factory, "carol", "c@x.com", "secret123", configureSettings: false);
        var alice = Authed(aliceTok);
        await Authed(bobTok).PutAsJsonAsync("/api/chat/settings", new { add_to_groups = "nobody" });
        await Authed(carolTok).PutAsJsonAsync("/api/chat/settings", new { add_to_groups = "everyone" });

        var created = await alice.PostAsJsonAsync("/api/chat/rooms/", new { name = "Matrix Group", members = new[] { "bob", "carol" } });
        created.EnsureSuccessStatusCode();
        var body = await created.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(2, body.GetProperty("members_count").GetInt32());

        var members = await (await alice.GetAsync("/api/chat/rooms/matrix-group/members/"))
            .Content.ReadFromJsonAsync<JsonElement>();
        var names = members.GetProperty("items").EnumerateArray()
            .Select(m => m.GetProperty("username").GetString()).ToList();
        Assert.Equal(new[] { "alice", "carol" }, names.OrderBy(n => n).ToArray());
    }

    [Fact]
    public async Task Matrix_RequireMessageApproval_ContactAllowed_OutsiderBlocked()
    {
        var (aliceTok, _, _) = await IntegrationHelpers.RegisterAndLoginAsync(_factory, "alice", "a@x.com", "secret123", configureSettings: false);
        var (bobTok, _, _) = await IntegrationHelpers.RegisterAndLoginAsync(_factory, "bob", "b@x.com", "secret123", configureSettings: false);
        var (charlieTok, _, _) = await IntegrationHelpers.RegisterAndLoginAsync(_factory, "charlie", "c@x.com", "secret123", configureSettings: false);
        var alice = Authed(aliceTok);
        var bob = Authed(bobTok);
        var charlie = Authed(charlieTok);

        // Establish contact first (approval off by default), then bob turns it on.
        var first = await alice.PostAsJsonAsync("/api/chat/rooms/", new { members = new[] { "bob" } });
        first.EnsureSuccessStatusCode();
        var slug = (await first.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("slug").GetString();

        await bob.PutAsJsonAsync("/api/chat/settings", new { require_message_approval = true });

        // Contact: allowed (returns the existing direct room; create semantics = 201).
        var contact = await alice.PostAsJsonAsync("/api/chat/rooms/", new { members = new[] { "bob" } });
        Assert.Equal(HttpStatusCode.Created, contact.StatusCode);
        Assert.Equal(slug, (await contact.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("slug").GetString());

        // Non-contact: blocked.
        var outsider = await charlie.PostAsJsonAsync("/api/chat/rooms/", new { members = new[] { "bob" } });
        Assert.Equal(HttpStatusCode.Forbidden, outsider.StatusCode);
        Assert.Equal("request_required", (await outsider.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());
    }

    [Fact]
    public async Task Matrix_ShowOnlineFalse_HiddenInPeerAndMembers()
    {
        var (aliceTok, _, _) = await IntegrationHelpers.RegisterAndLoginAsync(_factory, "alice", "a@x.com", "secret123");
        var (bobTok, _, _) = await IntegrationHelpers.RegisterAndLoginAsync(_factory, "bob", "b@x.com", "secret123");
        var alice = Authed(aliceTok);
        var bob = Authed(bobTok);

        var created = await alice.PostAsJsonAsync("/api/chat/rooms/", new { members = new[] { "bob" } });
        created.EnsureSuccessStatusCode();
        var slug = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("slug").GetString();

        await bob.PutAsJsonAsync("/api/chat/settings", new { show_online = false });

        var preview = await (await alice.GetAsync("/api/chat/rooms/preview/"))
            .Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(JsonValueKind.Null, preview.GetProperty("items")[0].GetProperty("peer").GetProperty("is_online").ValueKind);

        var members = await (await alice.GetAsync($"/api/chat/rooms/{slug}/members/"))
            .Content.ReadFromJsonAsync<JsonElement>();
        var bobEntry = members.GetProperty("items").EnumerateArray()
            .First(m => m.GetProperty("username").GetString() == "bob");
        Assert.Equal(JsonValueKind.Null, bobEntry.GetProperty("is_online").ValueKind);
    }
}

// Step 3 review item 4: Rooms:MaxMembersPerRoom + per-endpoint rate limits.
// Env vars are read when the app starts, so they are set before factory creation
// (same pattern as SignupRateLimitTests).
public class RoomsLimitsTests : IAsyncLifetime
{
    private CustomWebApplicationFactory _factory = null!;

    public async Task InitializeAsync()
    {
        Environment.SetEnvironmentVariable("Rooms__MaxMembersPerRoom", "2");
        Environment.SetEnvironmentVariable("Rooms__Join__PermitLimit", "2");
        Environment.SetEnvironmentVariable("Rooms__Discover__PermitLimit", "2");
        Environment.SetEnvironmentVariable("Rooms__MarkRead__PermitLimit", "2");
        _factory = new CustomWebApplicationFactory();
        _factory.EnsureDb();
        await Task.CompletedTask;
    }

    public Task DisposeAsync()
    {
        _factory.Dispose();
        Environment.SetEnvironmentVariable("Rooms__MaxMembersPerRoom", null);
        Environment.SetEnvironmentVariable("Rooms__Join__PermitLimit", null);
        Environment.SetEnvironmentVariable("Rooms__Discover__PermitLimit", null);
        Environment.SetEnvironmentVariable("Rooms__MarkRead__PermitLimit", null);
        return Task.CompletedTask;
    }

    private HttpClient Authed(string token)
    {
        var c = _factory.CreateClient();
        c.DefaultRequestHeaders.Authorization = new("Bearer", token);
        return c;
    }

    [Fact]
    public async Task CreateRoom_ExceedingMaxMembers_Returns409RoomFull()
    {
        var (aliceTok, _, _) = await IntegrationHelpers.RegisterAndLoginAsync(_factory, "alice", "a@x.com", "secret123");
        await IntegrationHelpers.RegisterAndLoginAsync(_factory, "bob", "b@x.com", "secret123");
        await IntegrationHelpers.RegisterAndLoginAsync(_factory, "carol", "c@x.com", "secret123");
        var alice = Authed(aliceTok);

        // creator + 2 added = 3 > MaxMembersPerRoom=2
        var res = await alice.PostAsJsonAsync("/api/chat/rooms/", new { name = "Too Big", members = new[] { "bob", "carol" } });
        Assert.Equal(HttpStatusCode.Conflict, res.StatusCode);
        Assert.Equal("room_full", (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());
    }

    [Fact]
    public async Task JoinExceedingMaxMembers_Returns409RoomFull()
    {
        var (aliceTok, _, _) = await IntegrationHelpers.RegisterAndLoginAsync(_factory, "alice", "a@x.com", "secret123");
        var (bobTok, _, _) = await IntegrationHelpers.RegisterAndLoginAsync(_factory, "bob", "b@x.com", "secret123");
        var (carolTok, _, _) = await IntegrationHelpers.RegisterAndLoginAsync(_factory, "carol", "c@x.com", "secret123");

        var created = await Authed(aliceTok).PostAsJsonAsync("/api/chat/rooms/", new { name = "Tiny" });
        created.EnsureSuccessStatusCode();

        var joinBob = await Authed(bobTok).PostAsync("/api/chat/rooms/tiny/join/", null);
        Assert.Equal(HttpStatusCode.OK, joinBob.StatusCode);

        var joinCarol = await Authed(carolTok).PostAsync("/api/chat/rooms/tiny/join/", null);
        Assert.Equal(HttpStatusCode.Conflict, joinCarol.StatusCode);
        Assert.Equal("room_full", (await joinCarol.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());
    }

    [Fact]
    public async Task Join_RateLimited_AfterPermitLimit()
    {
        var (aliceTok, _, _) = await IntegrationHelpers.RegisterAndLoginAsync(_factory, "alice", "a@x.com", "secret123");
        var (daveTok, _, _) = await IntegrationHelpers.RegisterAndLoginAsync(_factory, "dave", "d@x.com", "secret123");
        await Authed(aliceTok).PostAsJsonAsync("/api/chat/rooms/", new { name = "Ratejoin" });
        var dave = Authed(daveTok);

        Assert.Equal(HttpStatusCode.OK, (await dave.PostAsync("/api/chat/rooms/ratejoin/join/", null)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await dave.PostAsync("/api/chat/rooms/ratejoin/join/", null)).StatusCode);
        var third = await dave.PostAsync("/api/chat/rooms/ratejoin/join/", null);
        Assert.Equal(HttpStatusCode.TooManyRequests, third.StatusCode);
        Assert.Equal("rate_limited", (await third.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());
        Assert.True(third.Headers.Contains("Retry-After"));
    }

    [Fact]
    public async Task Discover_RateLimited_AfterPermitLimit()
    {
        var (erinTok, _, _) = await IntegrationHelpers.RegisterAndLoginAsync(_factory, "erin", "e@x.com", "secret123");
        var erin = Authed(erinTok);

        Assert.Equal(HttpStatusCode.OK, (await erin.GetAsync("/api/chat/rooms/discover/")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await erin.GetAsync("/api/chat/rooms/discover/")).StatusCode);
        var third = await erin.GetAsync("/api/chat/rooms/discover/");
        Assert.Equal(HttpStatusCode.TooManyRequests, third.StatusCode);
        Assert.Equal("rate_limited", (await third.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());
    }

    [Fact]
    public async Task MarkRead_RateLimited_AfterPermitLimit()
    {
        var (aliceTok, aliceId, _) = await IntegrationHelpers.RegisterAndLoginAsync(_factory, "alice", "a@x.com", "secret123");
        var (bobTok, bobId, _) = await IntegrationHelpers.RegisterAndLoginAsync(_factory, "bob", "b@x.com", "secret123");
        var alice = Authed(aliceTok);

        var created = await alice.PostAsJsonAsync("/api/chat/rooms/", new { name = "RateRead", members = new[] { "bob" } });
        created.EnsureSuccessStatusCode();
        var createdBody = await created.Content.ReadFromJsonAsync<JsonElement>();
        var roomId = createdBody.GetProperty("id").GetInt64();
        var slug = createdBody.GetProperty("slug").GetString()!; // one member => direct room slug

        long msgId;
        using (var db = _factory.CreateContext())
        {
            var msg = new Message { RoomId = roomId, SenderId = bobId, Content = "seeded", Timestamp = DateTime.UtcNow };
            db.Messages.Add(msg);
            await db.SaveChangesAsync();
            var room = await db.Rooms.FirstAsync(r => r.Id == roomId);
            room.LastMessageId = msg.Id;
            room.LastMessageAt = msg.Timestamp;
            await db.SaveChangesAsync();
            msgId = msg.Id;
        }
        _ = bobTok;

        Assert.Equal(HttpStatusCode.OK, (await alice.PostAsJsonAsync($"/api/chat/rooms/{slug}/read/", new { up_to_message_id = msgId })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await alice.PostAsJsonAsync($"/api/chat/rooms/{slug}/read/", new { up_to_message_id = msgId })).StatusCode);
        var third = await alice.PostAsJsonAsync($"/api/chat/rooms/{slug}/read/", new { up_to_message_id = msgId });
        Assert.Equal(HttpStatusCode.TooManyRequests, third.StatusCode);
        Assert.Equal("rate_limited", (await third.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());
    }
}
