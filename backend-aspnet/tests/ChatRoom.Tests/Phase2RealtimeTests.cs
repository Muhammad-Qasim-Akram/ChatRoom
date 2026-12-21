using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ChatRoom.Api.Data.Entities;
using ChatRoom.Api.Files;
using ChatRoom.Api.Realtime;
using ChatRoom.Api.Services;
using ChatRoom.Api.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Xunit;

namespace ChatRoom.Tests;

// Phase 2: tickets, ping/pong, typing, idempotent sends, presence, history.
public class Phase2RealtimeTests : IAsyncLifetime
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

    private async Task<(string AliceTok, string BobTok, string Slug, long RoomId)> DirectRoomAsync()
    {
        var (aliceTok, _, _) = await IntegrationHelpers.RegisterAndLoginAsync(_factory, "alice", "a@x.com", "secret123");
        var (bobTok, _, _) = await IntegrationHelpers.RegisterAndLoginAsync(_factory, "bob", "b@x.com", "secret123");
        var created = await Authed(aliceTok).PostAsJsonAsync("/api/chat/rooms/", new { members = new[] { "bob" } });
        created.EnsureSuccessStatusCode();
        var body = await created.Content.ReadFromJsonAsync<JsonElement>();
        return (aliceTok, bobTok, body.GetProperty("slug").GetString()!, body.GetProperty("id").GetInt64());
    }

    [Fact]
    public async Task Ticket_AllowsSocket_AndIsSingleUse()
    {
        var (aliceTok, _, slug, _) = await DirectRoomAsync();
        var alice = Authed(aliceTok);

        var ticketRes = await alice.PostAsJsonAsync("/api/ws/ticket", new { kind = "chat", room_slug = slug });
        Assert.Equal(HttpStatusCode.OK, ticketRes.StatusCode);
        var body = await ticketRes.Content.ReadFromJsonAsync<JsonElement>();
        var ticket = body.GetProperty("ticket").GetString()!;
        Assert.Equal(30, body.GetProperty("expires_in").GetInt32());

        using var ws = await TestWebSocket.ConnectAsync(_factory.Server, $"/ws/chat/{slug}/?ticket={Uri.EscapeDataString(ticket)}");
        await TestWebSocket.SendAsync(ws, JsonSerializer.Serialize(new { type = "message", message = "via ticket" }));
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var frame = await TestWebSocket.ReceiveTypeAsync(ws, "message", cts.Token);
        Assert.Equal("via ticket", frame.GetProperty("message").GetString());

        var reauthResponse = await alice.PostAsJsonAsync("/api/ws/ticket", new { kind = "chat", room_slug = slug });
        var reauthTicket = (await reauthResponse.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("ticket").GetString()!;
        await TestWebSocket.SendAsync(ws, JsonSerializer.Serialize(new { type = "reauth", ticket = reauthTicket }));
        Assert.Equal("reauth_ok", (await TestWebSocket.ReceiveTypeAsync(ws, "reauth_ok", cts.Token))
            .GetProperty("type").GetString());

        // Single-use: reusing the consumed ticket fails the upgrade.
        await Assert.ThrowsAnyAsync<Exception>(() =>
            TestWebSocket.ConnectAsync(_factory.Server, $"/ws/chat/{slug}/?ticket={Uri.EscapeDataString(ticket)}"));

        // A reconnect obtains a fresh ticket and can authenticate normally.
        var reconnectTicketResponse = await alice.PostAsJsonAsync("/api/ws/ticket", new { kind = "chat", room_slug = slug });
        var reconnectTicket = (await reconnectTicketResponse.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("ticket").GetString()!;
        using var reconnect = await TestWebSocket.ConnectAsync(
            _factory.Server, $"/ws/chat/{slug}/?ticket={Uri.EscapeDataString(reconnectTicket)}");
        await TestWebSocket.SendAsync(reconnect, "{\"type\":\"ping\"}");
        using var reconnectCts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        Assert.Equal("pong", (await TestWebSocket.ReceiveTypeAsync(reconnect, "pong", reconnectCts.Token))
            .GetProperty("type").GetString());
    }

    [Fact]
    public async Task Ticket_UserSocket_AndReauthentication_Work()
    {
        var (aliceTok, _, _) = await IntegrationHelpers.RegisterAndLoginAsync(
            _factory, "alice", "a@x.com");
        var alice = Authed(aliceTok);
        var firstResponse = await alice.PostAsJsonAsync("/api/ws/ticket", new
        {
            kind = "user", client_id = "alice-client",
        });
        firstResponse.EnsureSuccessStatusCode();
        var firstTicket = (await firstResponse.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("ticket").GetString()!;
        using var socket = await TestWebSocket.ConnectAsync(
            _factory.Server, $"/ws/user/?ticket={Uri.EscapeDataString(firstTicket)}&client_id=alice-client");

        var reauthResponse = await alice.PostAsJsonAsync("/api/ws/ticket", new
        {
            kind = "user", client_id = "alice-client",
        });
        reauthResponse.EnsureSuccessStatusCode();
        var reauthTicket = (await reauthResponse.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("ticket").GetString()!;
        await TestWebSocket.SendAsync(socket, JsonSerializer.Serialize(new { type = "reauth", ticket = reauthTicket }));
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        Assert.Equal("reauth_ok", (await TestWebSocket.ReceiveTypeAsync(socket, "reauth_ok", cts.Token))
            .GetProperty("type").GetString());

        var wrongBindingResponse = await alice.PostAsJsonAsync("/api/ws/ticket", new
        {
            kind = "user", client_id = "other-client",
        });
        wrongBindingResponse.EnsureSuccessStatusCode();
        var wrongBindingTicket = (await wrongBindingResponse.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("ticket").GetString()!;
        await TestWebSocket.SendAsync(socket, JsonSerializer.Serialize(new { type = "reauth", ticket = wrongBindingTicket }));
        Assert.Equal("reauth_failed", (await TestWebSocket.ReceiveTypeAsync(socket, "reauth_failed", cts.Token))
            .GetProperty("type").GetString());
    }

    [Fact]
    public async Task Ticket_RejectsWrongRoomAndClientBinding()
    {
        var (aliceTok, _, slug, _) = await DirectRoomAsync();
        var alice = Authed(aliceTok);
        var response = await alice.PostAsJsonAsync("/api/ws/ticket", new
        {
            kind = "chat", room_slug = slug, client_id = "expected-client",
        });
        response.EnsureSuccessStatusCode();
        var ticket = (await response.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("ticket").GetString()!;

        await Assert.ThrowsAnyAsync<Exception>(() => TestWebSocket.ConnectAsync(
            _factory.Server,
            $"/ws/chat/not-{slug}/?ticket={Uri.EscapeDataString(ticket)}&client_id=expected-client"));

        response = await alice.PostAsJsonAsync("/api/ws/ticket", new
        {
            kind = "chat", room_slug = slug, client_id = "expected-client",
        });
        ticket = (await response.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("ticket").GetString()!;
        await Assert.ThrowsAnyAsync<Exception>(() => TestWebSocket.ConnectAsync(
            _factory.Server,
            $"/ws/chat/{slug}/?ticket={Uri.EscapeDataString(ticket)}&client_id=other-client"));
    }

    [Fact]
    public async Task Ticket_RevokedUser_IsRejected()
    {
        var (aliceTok, _, slug, _) = await DirectRoomAsync();
        var alice = Authed(aliceTok);
        var response = await alice.PostAsJsonAsync("/api/ws/ticket", new { kind = "chat", room_slug = slug });
        var ticket = (await response.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("ticket").GetString()!;
        using (var scope = _factory.Services.CreateScope())
        {
            var versionCache = scope.ServiceProvider.GetRequiredService<ITokenVersionCache>();
            var aliceId = await scope.ServiceProvider.GetRequiredService<ChatRoom.Api.Data.AppDbContext>()
                .Users.Where(user => user.Username == "alice").Select(user => user.Id).SingleAsync();
            await versionCache.IncrementTokenVersionAsync(aliceId, CancellationToken.None);
        }
        await Assert.ThrowsAnyAsync<Exception>(() => TestWebSocket.ConnectAsync(
            _factory.Server, $"/ws/chat/{slug}/?ticket={Uri.EscapeDataString(ticket)}"));
    }

    [Fact]
    public async Task Ticket_InvalidKind_400()
    {
        var (aliceTok, _, _) = await IntegrationHelpers.RegisterAndLoginAsync(_factory, "alice", "a@x.com", "secret123");
        var res = await Authed(aliceTok).PostAsJsonAsync("/api/ws/ticket", new { kind = "bogus" });
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        Assert.Equal("invalid_kind", (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());
    }

    [Fact]
    public async Task Ping_RepliesPong()
    {
        var (aliceTok, _, slug, _) = await DirectRoomAsync();
        using var ws = await TestWebSocket.ConnectAsync(_factory.Server, $"/ws/chat/{slug}/?token={Uri.EscapeDataString(aliceTok)}");
        await TestWebSocket.SendAsync(ws, "{\"type\":\"ping\"}");
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var frame = await TestWebSocket.ReceiveTypeAsync(ws, "pong", cts.Token);
        Assert.Equal("pong", frame.GetProperty("type").GetString());
    }

    [Fact]
    public async Task Typing_BroadcastToOtherMembersOnly_AndThrottled()
    {
        var (aliceTok, bobTok, slug, _) = await DirectRoomAsync();
        using var aliceWs = await TestWebSocket.ConnectAsync(_factory.Server, $"/ws/chat/{slug}/?token={Uri.EscapeDataString(aliceTok)}");
        using var bobWs = await TestWebSocket.ConnectAsync(_factory.Server, $"/ws/chat/{slug}/?token={Uri.EscapeDataString(bobTok)}");

        await TestWebSocket.SendAsync(aliceWs, "{\"type\":\"typing\",\"state\":\"start\"}");
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var frame = await TestWebSocket.ReceiveTypeAsync(bobWs, "typing", cts.Token);
        Assert.Equal("alice", frame.GetProperty("username").GetString());
        Assert.Equal("start", frame.GetProperty("state").GetString());
        Assert.Equal(slug, frame.GetProperty("room_slug").GetString());

        // Immediate second start is throttled (1 per 2s): bob gets nothing more.
        await TestWebSocket.SendAsync(aliceWs, "{\"type\":\"typing\",\"state\":\"start\"}");
        using var cts2 = new CancellationTokenSource(TimeSpan.FromMilliseconds(1200));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            TestWebSocket.ReceiveTypeAsync(bobWs, "typing", cts2.Token));
    }

    [Fact]
    public async Task IdempotentSend_SameClientMsgId_ReturnsOriginalOnce()
    {
        var (aliceTok, _, slug, roomId) = await DirectRoomAsync();
        using var ws = await TestWebSocket.ConnectAsync(_factory.Server, $"/ws/chat/{slug}/?token={Uri.EscapeDataString(aliceTok)}");

        await TestWebSocket.SendAsync(ws, JsonSerializer.Serialize(new { type = "message", message = "original", client_message_id = "abc-1" }));
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var first = await TestWebSocket.ReceiveTypeAsync(ws, "message", cts.Token);
        var messageId = first.GetProperty("message_id").GetInt64();

        await TestWebSocket.SendAsync(ws, JsonSerializer.Serialize(new { type = "message", message = "changed", client_message_id = "abc-1" }));
        var second = await TestWebSocket.ReceiveTypeAsync(ws, "message", cts.Token);
        Assert.Equal(messageId, second.GetProperty("message_id").GetInt64());
        Assert.True(second.GetProperty("deduped").GetBoolean());
        Assert.Equal("original", second.GetProperty("message").GetString());

        using var db = _factory.CreateContext();
        Assert.Equal(1, await db.Messages.AsNoTracking().CountAsync(m => m.RoomId == roomId));
    }

    [Fact]
    public async Task InvalidClientMsgId_Rejected()
    {
        var (_, _, slug, roomId) = await DirectRoomAsync();
        await IntegrationHelpers.RegisterAndLoginAsync(_factory, "carol", "c@x.com", "secret123");
        using var db0 = _factory.CreateContext();
        var carolTok = await LoginAsync("carol");
        var created = await Authed(carolTok).PostAsJsonAsync("/api/chat/rooms/", new { name = "BadId Room" });
        created.EnsureSuccessStatusCode();
        _ = roomId;
        _ = slug;

        using var ws = await TestWebSocket.ConnectAsync(_factory.Server, $"/ws/chat/badid-room/?token={Uri.EscapeDataString(carolTok)}");
        await TestWebSocket.SendAsync(ws, JsonSerializer.Serialize(new { type = "message", message = "x", client_message_id = "bad id!" }));
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var frame = await TestWebSocket.ReceiveTypeAsync(ws, "message_error", cts.Token);
        Assert.Equal("invalid_client_msg_id", frame.GetProperty("code").GetString());
    }

    private async Task<string> LoginAsync(string username)
    {
        var client = _factory.CreateClient();
        var res = await client.PostAsJsonAsync("/api/auth/login/", new { username, password = "secret123" });
        res.EnsureSuccessStatusCode();
        return (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("access").GetString()!;
    }

    [Fact]
    public async Task Presence_BroadcastToContacts_AndEndpoint()
    {
        var (aliceTok, bobTok, _, _) = await DirectRoomAsync();
        await IntegrationHelpers.RegisterAndLoginAsync(_factory, "carol", "c@x.com", "secret123");
        var carolTok = await LoginAsync("carol");

        async Task<System.Net.WebSockets.WebSocket> ConnectUserSocket(string token, string clientId)
        {
            var uri = new Uri($"ws://localhost/ws/user/?token={Uri.EscapeDataString(token)}&client_id={clientId}");
            for (var attempt = 0; ; attempt++)
            {
                try
                {
                    return await _factory.Server.CreateWebSocketClient().ConnectAsync(uri, CancellationToken.None);
                }
                catch (Exception) when (attempt < 5)
                {
                    await Task.Delay(250);
                }
            }
        }

        using var bobUserWs = await ConnectUserSocket(bobTok, "bob-dev");
        using var aliceUserWs = await ConnectUserSocket(aliceTok, "alice-dev");
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var frame = await TestWebSocket.ReceiveTypeAsync(bobUserWs, "presence", cts.Token);
        Assert.Equal("alice", frame.GetProperty("username").GetString());
        Assert.True(frame.GetProperty("is_online").GetBoolean());

        // Endpoint: contact sees bob online via his /ws/user socket.
        var presence = await (await Authed(aliceTok).GetAsync("/api/chat/presence/?usernames=bob"))
            .Content.ReadFromJsonAsync<JsonElement>();
        var entry = presence.EnumerateArray().First(e => e.GetProperty("username").GetString() == "bob");
        Assert.True(entry.GetProperty("is_online").GetBoolean());

        // Non-contact: bob omitted entirely.
        var outsider = await (await Authed(carolTok).GetAsync("/api/chat/presence/?usernames=bob"))
            .Content.ReadFromJsonAsync<JsonElement>();
        Assert.Empty(outsider.EnumerateArray());
    }

    [Fact]
    public async Task History_AfterId_AscendingWithHasMore()
    {
        var (aliceTok, _, _, roomId) = await DirectRoomAsync();
        long aliceId;
        using (var db = _factory.CreateContext())
            aliceId = await db.Users.AsNoTracking().Where(u => u.Username == "alice").Select(u => u.Id).FirstAsync();
        using (var db = _factory.CreateContext())
        {
            for (var i = 0; i < 3; i++)
                db.Messages.Add(new Message { RoomId = roomId, SenderId = aliceId, Content = $"m{i}", Timestamp = DateTime.UtcNow.AddSeconds(i) });
            await db.SaveChangesAsync();
        }
        long firstId;
        long secondId;
        using (var db = _factory.CreateContext())
        {
            var ids = await db.Messages.AsNoTracking().Where(m => m.RoomId == roomId).OrderBy(m => m.Id).Select(m => m.Id).ToListAsync();
            firstId = ids[0];
            secondId = ids[1];
        }

        var page1 = await (await Authed(aliceTok).GetAsync($"/api/chat/rooms/{DirectSlug(roomId)}/messages/?after_id={firstId}&limit=1"))
            .Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(page1.GetProperty("has_more").GetBoolean());
        Assert.Equal(1, page1.GetProperty("messages").GetArrayLength());
        Assert.Equal(secondId, page1.GetProperty("messages")[0].GetProperty("id").GetInt64());

        var page2 = await (await Authed(aliceTok).GetAsync($"/api/chat/rooms/{DirectSlug(roomId)}/messages/?after_id={secondId}&limit=10"))
            .Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(page2.GetProperty("has_more").GetBoolean());
        Assert.Equal(1, page2.GetProperty("messages").GetArrayLength());
    }

    private string DirectSlug(long roomId)
    {
        using var db = _factory.CreateContext();
        return db.Rooms.AsNoTracking().First(r => r.Id == roomId).Slug;
    }
}

public class Phase2UnitTests
{
    [Fact]
    public void Ticket_ConcurrentConsumption_AllowsExactlyOneConsumer()
    {
        var service = new InMemoryWsTicketService();
        var ticket = service.Create(new WsTicketInfo(
            1, 0, DateTime.UtcNow.AddMinutes(15), null, "chat", "general", null));
        var successes = 0;
        Parallel.For(0, 128, index =>
        {
            if (service.TryConsume(ticket, "chat", out var consumed))
            {
                Assert.NotNull(consumed);
                Interlocked.Increment(ref successes);
            }
        });
        Assert.Equal(1, successes);
    }

    [Fact]
    public void Ticket_SingleUse_KindMismatchNotBurned_ExpiredRejected()
    {
        var svc = new InMemoryWsTicketService(new WebSocketsOptions { TicketTtlSeconds = 30 });
        var info = new WsTicketInfo(1, 0, DateTime.UtcNow.AddMinutes(15), "fam", "chat", "general", null);

        var t1 = svc.Create(info);
        Assert.False(svc.TryConsume(t1, "user", out _)); // wrong kind does not burn it
        Assert.True(svc.TryConsume(t1, "chat", out var consumed));
        Assert.Equal(1, consumed!.UserId);
        Assert.False(svc.TryConsume(t1, "chat", out _)); // single-use

        var expiring = new InMemoryWsTicketService(new WebSocketsOptions { TicketTtlSeconds = 0 });
        var t2 = expiring.Create(info);
        Assert.False(expiring.TryConsume(t2, "chat", out _));
    }

    [Fact]
    public async Task SaveMessage_DuplicateClientMsgId_DedupedAtServiceLevel()
    {
        var (db, _) = await TestDb.NewAsync();
        var a = new User { Username = "alice", NormalizedUsername = "alice", Email = "alice@test.com", NormalizedEmail = "alice@test.com", Password = "x", DateJoined = DateTime.UtcNow, IsActive = true };
        db.Users.Add(a);
        await db.SaveChangesAsync();
        var room = new Room { Name = "General", Slug = "general", CreatedAt = DateTime.UtcNow, RoomType = RoomTypes.Public, CreatedBy = a.Id };
        room.RoomMembers.Add(new RoomMember { User = a, Role = RoomRoles.Owner, JoinedAt = DateTime.UtcNow });
        db.RoomMembers.AddRange(room.RoomMembers);
        db.Rooms.Add(room);
        await db.SaveChangesAsync();

        var svc = new RealtimeService(db, new RoomAccessService(db), new WebSocketRoomConnectionManager(),
            new WebSocketUserConnectionManager(), Options.Create(new StorageOptions()), new FakeFileStorage(),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<RealtimeService>.Instance, new FakeRobotService());
        var f1 = await svc.SaveMessageAsync(a, room, "one", Array.Empty<IncomingAttachment>(), CancellationToken.None, "dup-1");
        var f2 = await svc.SaveMessageAsync(a, room, "two", Array.Empty<IncomingAttachment>(), CancellationToken.None, "dup-1");
        Assert.Contains("\"deduped\":true", f2);
        Assert.Contains("\"message_id\":", f1);
        Assert.Equal(1, await db.Messages.CountAsync());
    }
}

public class WebSocketCompatibilityTests
{
    [Fact]
    public void LegacyQueryTokenAuthenticationIsDisabledByDefault()
    {
        Assert.False(new WebSocketsOptions().AllowQueryToken);
    }

    [Fact]
    public async Task LegacyQueryTokenCanBeDisabledWhileTicketsRemainSupported()
    {
        Environment.SetEnvironmentVariable("WebSockets__AllowQueryToken", "false");
        try
        {
            using var factory = new CustomWebApplicationFactory();
            factory.EnsureDb();
            var (token, userId, _) = await IntegrationHelpers.RegisterAndLoginAsync(
                factory, "compatuser", "compat@example.test");
            using var client = factory.CreateClient();
            client.DefaultRequestHeaders.Authorization = new("Bearer", token);
            var roomResponse = await client.PostAsJsonAsync("/api/chat/rooms/", new { name = "Compatibility" });
            roomResponse.EnsureSuccessStatusCode();
            var room = await roomResponse.Content.ReadFromJsonAsync<JsonElement>();
            var slug = room.GetProperty("slug").GetString()!;

            await Assert.ThrowsAnyAsync<Exception>(() => TestWebSocket.ConnectAsync(
                factory.Server, $"/ws/chat/{slug}/?token={Uri.EscapeDataString(token)}"));
            await Assert.ThrowsAnyAsync<Exception>(() => TestWebSocket.ConnectAsync(
                factory.Server, $"/ws/user/?token={Uri.EscapeDataString(token)}&client_id=compat-client"));

            var response = await client.PostAsJsonAsync("/api/ws/ticket", new
            {
                kind = "chat", room_slug = slug,
            });
            response.EnsureSuccessStatusCode();
            var ticket = (await response.Content.ReadFromJsonAsync<JsonElement>())
                .GetProperty("ticket").GetString()!;
            using var socket = await TestWebSocket.ConnectAsync(
                factory.Server, $"/ws/chat/{slug}/?ticket={Uri.EscapeDataString(ticket)}");

            var userTicketResponse = await client.PostAsJsonAsync("/api/ws/ticket", new
            {
                kind = "user", client_id = "compat-client",
            });
            userTicketResponse.EnsureSuccessStatusCode();
            var userTicket = (await userTicketResponse.Content.ReadFromJsonAsync<JsonElement>())
                .GetProperty("ticket").GetString()!;
            using var userSocket = await TestWebSocket.ConnectAsync(
                factory.Server, $"/ws/user/?ticket={Uri.EscapeDataString(userTicket)}&client_id=compat-client");
            Assert.True(userId > 0);
        }
        finally
        {
            Environment.SetEnvironmentVariable("WebSockets__AllowQueryToken", null);
        }
    }

    [Fact]
    public async Task InvalidTicketDoesNotFallBackToValidLegacyQueryToken()
    {
        using var factory = new CustomWebApplicationFactory();
        factory.EnsureDb();
        var (token, _, _) = await IntegrationHelpers.RegisterAndLoginAsync(
            factory, "precedenceuser", "precedence@example.test");
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new("Bearer", token);
        var roomResponse = await client.PostAsJsonAsync("/api/chat/rooms/", new { name = "Ticket precedence" });
        roomResponse.EnsureSuccessStatusCode();
        var room = await roomResponse.Content.ReadFromJsonAsync<JsonElement>();
        var slug = room.GetProperty("slug").GetString()!;

        await Assert.ThrowsAnyAsync<Exception>(() => TestWebSocket.ConnectAsync(
            factory.Server,
            $"/ws/chat/{slug}/?ticket=invalid-ticket&token={Uri.EscapeDataString(token)}"));
    }
}
