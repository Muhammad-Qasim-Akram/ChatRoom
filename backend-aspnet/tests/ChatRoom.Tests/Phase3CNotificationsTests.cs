using System.Net;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Text.Json;
using ChatRoom.Api.Data.Entities;
using ChatRoom.Api.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace ChatRoom.Tests;

// Phase 3C: notification types/coalescing/mentions/mute, paged list + read-one/
// delete/clear, mute endpoints, request + added-to-room + missed-call notifications.
public class Phase3CNotificationsTests : IAsyncLifetime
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

    private async Task<(string Tok, long Id)> RegisterAsync(string username)
    {
        var (tok, id, _) = await IntegrationHelpers.RegisterAndLoginAsync(_factory, username, $"{username}@x.com", "secret123");
        return (tok, id);
    }

    private async Task<(string Slug, long RoomId)> DirectRoomAsync(string aliceTok, string other = "bob")
    {
        var created = await Authed(aliceTok).PostAsJsonAsync("/api/chat/rooms/", new { members = new[] { other } });
        created.EnsureSuccessStatusCode();
        var body = await created.Content.ReadFromJsonAsync<JsonElement>();
        return (body.GetProperty("slug").GetString()!, body.GetProperty("id").GetInt64());
    }

    // The shared in-memory SQLite connection can transiently report "active
    // statements" / handshake 500s while a just-finished WS handler is still
    // wrapping up server-side; retry connects and notification reads briefly.
    private async Task<WebSocket> ConnectWsAsync(string tok, string slug)
    {
        var path = $"/ws/chat/{slug}/?token={Uri.EscapeDataString(tok)}";
        for (var attempt = 0; ; attempt++)
        {
            try { return await TestWebSocket.ConnectAsync(_factory.Server, path); }
            catch (Exception) when (attempt < 10)
            {
                await Task.Delay(250);
            }
        }
    }

    private async Task SendWsAsync(string tok, string slug, string text)
    {
        using var ws = await ConnectWsAsync(tok, slug);
        await TestWebSocket.SendAsync(ws, JsonSerializer.Serialize(new { type = "message", message = text }));
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await TestWebSocket.ReceiveTypeAsync(ws, "message", cts.Token);
    }

    private async Task<List<Notification>> NotificationsForAsync(long recipientId)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                using var db = _factory.CreateContext();
                return await db.Notifications.AsNoTracking()
                    .Where(n => n.RecipientId == recipientId).OrderBy(n => n.Id).ToListAsync();
            }
            catch (Exception ex) when (attempt < 40 && ex is SqliteException or InvalidOperationException)
            {
                await Task.Delay(100);
            }
        }
    }

    [Fact]
    public async Task TwoMessages_CoalesceIntoOneUnreadWithCount2()
    {
        var (aliceTok, _) = await RegisterAsync("alice");
        var (_, bobId) = await RegisterAsync("bob");
        var (slug, roomId) = await DirectRoomAsync(aliceTok);

        await SendWsAsync(aliceTok, slug, "first");
        await SendWsAsync(aliceTok, slug, "second");

        var notifs = await NotificationsForAsync(bobId);
        var msg = Assert.Single(notifs.Where(n => n.Type == Notification.TypeMessage));
        Assert.False(msg.IsRead);
        Assert.Equal(roomId, msg.RoomId);
        var payload = JsonDocument.Parse(msg.Payload!).RootElement;
        Assert.Equal(2, payload.GetProperty("count").GetInt32());
        Assert.Equal("alice", payload.GetProperty("sender_username").GetString());
    }

    [Fact]
    public async Task Mention_NotifiesEvenWhenMuted_AndPlainMessageSuppressed()
    {
        var (aliceTok, _) = await RegisterAsync("alice");
        var (_, bobId) = await RegisterAsync("bob");
        var (slug, roomId) = await DirectRoomAsync(aliceTok);

        using (var db = _factory.CreateContext())
        {
            var member = await db.RoomMembers.FirstAsync(m => m.RoomId == roomId && m.UserId == bobId);
            member.MutedUntil = DateTime.UtcNow.AddHours(1);
            await db.SaveChangesAsync();
        }

        await SendWsAsync(aliceTok, slug, "plain hello");
        Assert.Empty(await NotificationsForAsync(bobId));

        await SendWsAsync(aliceTok, slug, "hey @bob look");
        var notifs = await NotificationsForAsync(bobId);
        var mention = Assert.Single(notifs.Where(n => n.Type == Notification.TypeMention));
        Assert.Equal(roomId, mention.RoomId);
        // Muted room: no coalesced message notification alongside the mention.
        Assert.Empty(notifs.Where(n => n.Type == Notification.TypeMessage));
    }

    [Fact]
    public async Task MentionsOnly_SuppressesPlainButAllowsMention()
    {
        var (aliceTok, _) = await RegisterAsync("alice");
        var (_, bobId) = await RegisterAsync("bob");
        var (slug, _) = await DirectRoomAsync(aliceTok);

        using (var db = _factory.CreateContext())
        {
            var settings = await db.UserSettings.FirstAsync(s => s.UserId == bobId);
            settings.NotifyMentionsOnly = true;
            await db.SaveChangesAsync();
        }

        await SendWsAsync(aliceTok, slug, "plain");
        Assert.Empty(await NotificationsForAsync(bobId));

        await SendWsAsync(aliceTok, slug, "@bob hi");
        var notifs = await NotificationsForAsync(bobId);
        Assert.Single(notifs.Where(n => n.Type == Notification.TypeMention));
        Assert.Empty(notifs.Where(n => n.Type == Notification.TypeMessage));
    }

    [Fact]
    public async Task RestReaction_NotifiesMessageSender()
    {
        var (aliceTok, aliceId) = await RegisterAsync("alice");
        var (bobTok, bobId) = await RegisterAsync("bob");
        var (_, roomId) = await DirectRoomAsync(aliceTok);
        var messageId = await IntegrationHelpers.CreateMessageAsync(_factory, roomId, aliceId, "hello");

        var res = await Authed(bobTok).PostAsJsonAsync($"/api/chat/messages/{messageId}/react/", new { emoji = "👍" });
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);

        var notifs = await NotificationsForAsync(aliceId);
        var reaction = Assert.Single(notifs.Where(n => n.Type == Notification.TypeReaction));
        var payload = JsonDocument.Parse(reaction.Payload!).RootElement;
        Assert.Equal("👍", payload.GetProperty("emoji").GetString());
        Assert.Equal(messageId, payload.GetProperty("message_id").GetInt64());
        _ = bobId;
    }

    [Fact]
    public async Task PagedList_CursorAndUnreadOnly_MarkReadOne_Delete_Clear()
    {
        var (aliceTok, aliceId) = await RegisterAsync("alice");
        var alice = Authed(aliceTok);

        using (var db = _factory.CreateContext())
        {
            for (var i = 1; i <= 3; i++)
            {
                db.Notifications.Add(new Notification
                {
                    RecipientId = aliceId, SenderId = aliceId, ActorId = aliceId,
                    Type = Notification.TypeMessage, NotifType = Notification.TypeMessage,
                    Preview = $"n{i}", IsRead = i == 3, ReadAt = i == 3 ? DateTime.UtcNow : null,
                    CreatedAt = DateTime.UtcNow.AddMinutes(-i),
                });
            }
            await db.SaveChangesAsync();
        }

        var page1 = await (await alice.GetAsync("/api/chat/notifications?limit=2")).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(2, page1.GetProperty("items").GetArrayLength());
        var cursor = page1.GetProperty("next_cursor").GetString();
        Assert.False(string.IsNullOrEmpty(cursor));

        var page2 = await (await alice.GetAsync($"/api/chat/notifications?limit=2&cursor={Uri.EscapeDataString(cursor!)}"))
            .Content.ReadFromJsonAsync<JsonElement>();
        Assert.Single(page2.GetProperty("items").EnumerateArray());
        Assert.Equal(JsonValueKind.Null, page2.GetProperty("next_cursor").ValueKind);

        var unread = await (await alice.GetAsync("/api/chat/notifications?unread_only=true"))
            .Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(2, unread.GetProperty("items").GetArrayLength());

        // Mark-read-one sets read_at.
        var firstId = page1.GetProperty("items")[0].GetProperty("id").GetInt64();
        var marked = await alice.PostAsync($"/api/chat/notifications/{firstId}/read", null);
        Assert.Equal(HttpStatusCode.OK, marked.StatusCode);
        var markedBody = await marked.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(markedBody.GetProperty("is_read").GetBoolean());
        Assert.Equal(JsonValueKind.String, markedBody.GetProperty("read_at").ValueKind);

        // Unknown id -> 404.
        var missing = await alice.PostAsync("/api/chat/notifications/999999/read", null);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);

        // Delete one, then clear the rest.
        var del = await alice.DeleteAsync($"/api/chat/notifications/{firstId}");
        Assert.Equal(HttpStatusCode.NoContent, del.StatusCode);

        var clear = await alice.PostAsync("/api/chat/notifications/clear", null);
        Assert.Equal(HttpStatusCode.OK, clear.StatusCode);
        Assert.Equal(2, (await clear.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("cleared").GetInt32());

        Assert.Empty(await NotificationsForAsync(aliceId));
    }

    [Fact]
    public async Task MuteEndpoints_SetClear_AndPreviewFlag()
    {
        var (aliceTok, _) = await RegisterAsync("alice");
        var (bobTok, _) = await RegisterAsync("bob");
        var (slug, _) = await DirectRoomAsync(aliceTok);
        var bob = Authed(bobTok);

        var past = await bob.PostAsJsonAsync($"/api/chat/rooms/{slug}/mute", new { until = DateTime.UtcNow.AddMinutes(-5).ToString("o") });
        Assert.Equal(HttpStatusCode.BadRequest, past.StatusCode);

        var until = DateTime.UtcNow.AddHours(2);
        var set = await bob.PostAsJsonAsync($"/api/chat/rooms/{slug}/mute", new { until = until.ToString("o") });
        Assert.Equal(HttpStatusCode.OK, set.StatusCode);
        Assert.True((await set.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("muted").GetBoolean());

        var preview = await (await bob.GetAsync("/api/chat/rooms/preview")).Content.ReadFromJsonAsync<JsonElement>();
        var item = preview.GetProperty("items").EnumerateArray().First(i => i.GetProperty("slug").GetString() == slug);
        Assert.True(item.GetProperty("muted").GetBoolean());

        var clear = await bob.DeleteAsync($"/api/chat/rooms/{slug}/mute");
        Assert.Equal(HttpStatusCode.OK, clear.StatusCode);
        Assert.False((await clear.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("muted").GetBoolean());

        var preview2 = await (await bob.GetAsync("/api/chat/rooms/preview")).Content.ReadFromJsonAsync<JsonElement>();
        var item2 = preview2.GetProperty("items").EnumerateArray().First(i => i.GetProperty("slug").GetString() == slug);
        Assert.False(item2.GetProperty("muted").GetBoolean());
    }

    [Fact]
    public async Task MessageRequest_NotifiesTarget_AndAcceptNotifiesSender()
    {
        var (aliceTok, aliceId) = await RegisterAsync("alice");
        var (bobTok, bobId) = await RegisterAsync("bob");
        var alice = Authed(aliceTok);
        var bob = Authed(bobTok);

        var created = await alice.PostAsJsonAsync("/api/chat/requests", new { to_username = "bob", first_message = "hi" });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var requestId = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt64();

        var bobNotifs = await NotificationsForAsync(bobId);
        var reqNotif = Assert.Single(bobNotifs.Where(n => n.Type == Notification.TypeMessageRequest));
        Assert.Equal(requestId, JsonDocument.Parse(reqNotif.Payload!).RootElement.GetProperty("request_id").GetInt64());

        var accept = await bob.PostAsync($"/api/chat/requests/{requestId}/accept", null);
        Assert.Equal(HttpStatusCode.OK, accept.StatusCode);

        var aliceNotifs = await NotificationsForAsync(aliceId);
        var accepted = Assert.Single(aliceNotifs.Where(n => n.Type == Notification.TypeRequestAccepted));
        Assert.Equal(requestId, JsonDocument.Parse(accepted.Payload!).RootElement.GetProperty("request_id").GetInt64());
    }

    [Fact]
    public async Task AddMembers_NotifiesAddedToRoomType()
    {
        var (aliceTok, _) = await RegisterAsync("alice");
        var (_, bobId) = await RegisterAsync("bob");
        var alice = Authed(aliceTok);

        var roomRes = await alice.PostAsJsonAsync("/api/chat/rooms/", new { name = "Club" });
        roomRes.EnsureSuccessStatusCode();
        var room = await roomRes.Content.ReadFromJsonAsync<JsonElement>();
        var slug = room.GetProperty("slug").GetString()!;

        var add = await alice.PostAsJsonAsync($"/api/chat/rooms/{slug}/members", new { members = new[] { "bob" } });
        Assert.Equal(HttpStatusCode.OK, add.StatusCode);

        var notifs = await NotificationsForAsync(bobId);
        var added = Assert.Single(notifs.Where(n => n.Type == Notification.TypeAddedToRoom));
        Assert.Equal(Notification.TypeAddedToRoom, added.NotifType);
        Assert.Equal(slug, JsonDocument.Parse(added.Payload!).RootElement.GetProperty("room_slug").GetString());
    }

    [Fact]
    public async Task MissedCall_NotifiesRingingParticipant()
    {
        var (aliceTok, aliceId) = await RegisterAsync("alice");
        var (bobTok, bobId) = await RegisterAsync("bob");
        var (slug, _) = await DirectRoomAsync(aliceTok);
        var alice = Authed(aliceTok);

        var start = await alice.PostAsJsonAsync("/api/calls", new { room_slug = slug, type = "audio" });
        Assert.Equal(HttpStatusCode.OK, start.StatusCode);
        var callId = Guid.Parse((await start.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString()!);

        // Backdate the ring past the timeout, then reconcile.
        using (var db = _factory.CreateContext())
        {
            var call = await db.Calls.FirstAsync(c => c.Id == callId);
            call.StartedAt = DateTime.UtcNow.AddMinutes(-5);
            await db.SaveChangesAsync();
        }

        using (var scope = _factory.Services.CreateScope())
        {
            var calls = scope.ServiceProvider.GetRequiredService<ICallsService>();
            await calls.ReconcileAsync(CancellationToken.None);
        }

        var bobNotifs = await NotificationsForAsync(bobId);
        var missed = Assert.Single(bobNotifs.Where(n => n.Type == Notification.TypeMissedCall));
        var payload = JsonDocument.Parse(missed.Payload!).RootElement;
        Assert.Equal(callId.ToString(), payload.GetProperty("call_id").GetString());
        Assert.Equal(slug, payload.GetProperty("room_slug").GetString());
        Assert.Equal("alice", payload.GetProperty("caller_username").GetString());

        // The caller gets no missed-call notification for their own call.
        Assert.Empty((await NotificationsForAsync(aliceId)).Where(n => n.Type == Notification.TypeMissedCall));
        _ = bobTok;
    }
}
