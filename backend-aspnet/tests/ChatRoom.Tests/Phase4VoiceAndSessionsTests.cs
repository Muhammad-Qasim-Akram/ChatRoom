using System.Net;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using ChatRoom.Api.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace ChatRoom.Tests;

// Phase 4: voice attachment metadata (validation/storage/projection) + auth sessions.
public class Phase4VoiceAndSessionsTests : IAsyncLifetime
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

    // EBML header containing the "webm" DocType (detected as audio/webm).
    private static readonly byte[] WebmBytes =
        new byte[] { 0x1A, 0x45, 0xDF, 0xA3, 0, 0, 0, 0 }
            .Concat(Encoding.ASCII.GetBytes("webm"))
            .Concat(new byte[16]).ToArray();
    private static readonly byte[] PngBytes = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 0 };

    private async Task<(string Slug, long RoomId, HttpClient Client)> RoomAsync(string tok)
    {
        var client = Authed(tok);
        var res = await client.PostAsJsonAsync("/api/chat/rooms/", new { name = "VoiceRoom" });
        res.EnsureSuccessStatusCode();
        var body = await res.Content.ReadFromJsonAsync<JsonElement>();
        return (body.GetProperty("slug").GetString()!, body.GetProperty("id").GetInt64(), client);
    }

    private async Task<long> UploadAsync(HttpClient client, long roomId, string name, string mime, byte[] bytes)
    {
        var init = await (await client.PostAsJsonAsync("/api/files/init", new { name, size = bytes.Length, mime, room_id = roomId }))
            .Content.ReadFromJsonAsync<JsonElement>();
        var uploadId = init.GetProperty("upload_id").GetInt64();
        _factory.Storage.PutPart(_factory.Storage.LastKey!, 1, bytes);
        var complete = await client.PostAsJsonAsync($"/api/files/{uploadId}/complete",
            new { parts = new[] { new { part_number = 1, etag = "etag1" } } });
        Assert.True(complete.IsSuccessStatusCode,
            $"complete failed ({(int)complete.StatusCode}): {await complete.Content.ReadAsStringAsync()}");
        return uploadId;
    }

    private async Task<JsonElement> SendWsAsync(string tok, string slug, object frame)
    {
        using var ws = await TestWebSocket.ConnectAsync(_factory.Server,
            $"/ws/chat/{slug}/?token={Uri.EscapeDataString(tok)}");
        await TestWebSocket.SendAsync(ws, JsonSerializer.Serialize(frame));
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        // Receive until a terminal frame (message or message_error).
        for (var i = 0; i < 10; i++)
        {
            var el = await TestWebSocket.ReceiveAsync(ws, cts.Token);
            var t = el.GetProperty("type").GetString();
            if (t is "message" or "message_error") return el;
        }
        throw new InvalidOperationException("no terminal frame");
    }

    private object VoiceFrame(long uploadId, object meta) => new
    {
        type = "message",
        message = "",
        attachments = new[] { new { upload_id = uploadId, name = "voice.webm", meta } },
    };

    [Fact]
    public async Task Voice_ValidMeta_StoredAndProjected()
    {
        var (aliceTok, _) = await RegisterAsync("alice");
        var (slug, roomId, client) = await RoomAsync(aliceTok);
        var uploadId = await UploadAsync(client, roomId, "voice.webm", "audio/webm", WebmBytes);

        var frame = await SendWsAsync(aliceTok, slug, VoiceFrame(uploadId,
            new { duration_ms = 1500, waveform = new[] { 1, 2, 3 } }));
        Assert.Equal("message", frame.GetProperty("type").GetString());
        var att = frame.GetProperty("attachments")[0];
        Assert.Equal("voice", att.GetProperty("kind").GetString());
        Assert.Equal("audio/webm", att.GetProperty("mime").GetString());
        Assert.Equal(1500, att.GetProperty("meta").GetProperty("duration_ms").GetInt32());
        Assert.Equal(3, att.GetProperty("meta").GetProperty("waveform").GetArrayLength());

        var row = await WithDbRetryAsync(db => db.MessageAttachments.AsNoTracking().SingleAsync());
        Assert.Equal(AttachmentKind.Voice, row.Kind);
        Assert.Contains("1500", row.Meta);

        // REST history projection carries kind + meta too.
        var history = await (await client.GetAsync($"/api/chat/rooms/{slug}/messages"))
            .Content.ReadFromJsonAsync<JsonElement>();
        var histAtt = history[0].GetProperty("attachments")[0];
        Assert.Equal("voice", histAtt.GetProperty("kind").GetString());
        Assert.Equal(1500, histAtt.GetProperty("meta").GetProperty("duration_ms").GetInt32());
    }

    private async Task<T> WithDbRetryAsync<T>(Func<ChatRoom.Api.Data.AppDbContext, Task<T>> query)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                using var db = _factory.CreateContext();
                return await query(db);
            }
            catch (Exception ex) when (attempt < 40
                && ex is Microsoft.Data.Sqlite.SqliteException or InvalidOperationException)
            {
                await Task.Delay(100);
            }
        }
    }

    [Fact]
    public async Task Voice_InvalidDuration_Rejected_MessageNotStored()
    {
        var (aliceTok, _) = await RegisterAsync("alice");
        var (slug, roomId, client) = await RoomAsync(aliceTok);
        var uploadId = await UploadAsync(client, roomId, "voice.webm", "audio/webm", WebmBytes);

        var frame = await SendWsAsync(aliceTok, slug, VoiceFrame(uploadId,
            new { duration_ms = 300001, waveform = new[] { 1 } }));
        Assert.Equal("message_error", frame.GetProperty("type").GetString());
        Assert.Equal("invalid_attachment_meta", frame.GetProperty("code").GetString());

        // DB counts with retry: the shared SQLite connection can transiently
        // report "active statements" while a just-finished handler wraps up.
        var messageCount = await WithDbRetryAsync(db => db.Messages.AsNoTracking().CountAsync(m => m.RoomId == roomId));
        Assert.Equal(0, messageCount);
        var attachmentCount = await WithDbRetryAsync(db => db.MessageAttachments.AsNoTracking().CountAsync());
        Assert.Equal(0, attachmentCount);
    }

    [Fact]
    public async Task Voice_InvalidWaveform_Rejected()
    {
        var (aliceTok, _) = await RegisterAsync("alice");
        var (slug, roomId, client) = await RoomAsync(aliceTok);
        var uploadId = await UploadAsync(client, roomId, "voice.webm", "audio/webm", WebmBytes);

        var frame = await SendWsAsync(aliceTok, slug, VoiceFrame(uploadId,
            new { duration_ms = 100, waveform = new[] { 0, 256 } }));
        Assert.Equal("invalid_attachment_meta", frame.GetProperty("code").GetString());
    }

    [Fact]
    public async Task Voice_MetaOnImage_Rejected()
    {
        var (aliceTok, _) = await RegisterAsync("alice");
        var (slug, roomId, client) = await RoomAsync(aliceTok);
        var uploadId = await UploadAsync(client, roomId, "a.png", "image/png", PngBytes);

        var frame = await SendWsAsync(aliceTok, slug, new
        {
            type = "message",
            message = "",
            attachments = new[] { new { upload_id = uploadId, name = "a.png", meta = new { duration_ms = 100 } } },
        });
        Assert.Equal("invalid_attachment_meta", frame.GetProperty("code").GetString());
    }

    [Fact]
    public async Task AudioWithoutMeta_StaysFileKind()
    {
        var (aliceTok, _) = await RegisterAsync("alice");
        var (slug, roomId, client) = await RoomAsync(aliceTok);
        var uploadId = await UploadAsync(client, roomId, "voice.webm", "audio/webm", WebmBytes);

        var frame = await SendWsAsync(aliceTok, slug, new
        {
            type = "message",
            message = "",
            attachments = new[] { new { upload_id = uploadId, name = "voice.webm" } },
        });
        Assert.Equal("message", frame.GetProperty("type").GetString());
        var att = frame.GetProperty("attachments")[0];
        Assert.Equal("file", att.GetProperty("kind").GetString());
        Assert.Equal(JsonValueKind.Null, att.GetProperty("meta").ValueKind);
    }

    // ---- sessions ----

    private async Task<(string Access, string Refresh)> LoginAsync(HttpClient anon, string username)
    {
        var res = await anon.PostAsJsonAsync("/api/auth/login", new { username, password = "secret123" });
        res.EnsureSuccessStatusCode();
        var body = await res.Content.ReadFromJsonAsync<JsonElement>();
        return (body.GetProperty("access").GetString()!, body.GetProperty("refresh").GetString());
    }

    [Fact]
    public async Task Sessions_ListCurrent_MaskedIp_AndRevoke()
    {
        var anon = _factory.CreateClient();
        var reg = await anon.PostAsJsonAsync("/api/auth/register", new
        {
            username = "alice", email = "alice@x.com", password = "secret123", password2 = "secret123",
        });
        Assert.Equal(HttpStatusCode.Created, reg.StatusCode);

        var (access1, refresh1) = await LoginAsync(anon, "alice");
        var (access2, refresh2) = await LoginAsync(anon, "alice");
        var client2 = Authed(access2);

        var sessions = await (await client2.GetAsync("/api/auth/sessions")).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(2, sessions.GetArrayLength());
        Assert.Single(sessions.EnumerateArray().Where(s => s.GetProperty("current").GetBoolean()));
        var other = sessions.EnumerateArray().Single(s => !s.GetProperty("current").GetBoolean());

        // Revoke the OTHER session: its refresh token must stop working.
        var del = await client2.DeleteAsync($"/api/auth/sessions/{other.GetProperty("id").GetString()}");
        Assert.Equal(HttpStatusCode.NoContent, del.StatusCode);

        var refreshOld = await anon.PostAsJsonAsync("/api/auth/refresh", new { refresh = refresh1 });
        Assert.Equal(HttpStatusCode.Unauthorized, refreshOld.StatusCode);

        var refreshOk = await anon.PostAsJsonAsync("/api/auth/refresh", new { refresh = refresh2 });
        Assert.Equal(HttpStatusCode.OK, refreshOk.StatusCode);

        var after = await (await client2.GetAsync("/api/auth/sessions")).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Single(after.EnumerateArray());

        // Unknown family -> 404 session_not_found.
        var missing = await client2.DeleteAsync($"/api/auth/sessions/{Guid.NewGuid()}");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Equal("session_not_found",
            (await missing.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());
        _ = access1;
    }

    [Fact]
    public async Task Sessions_SeededIpMasked_AndOtherUserCannotRevoke()
    {
        var (aliceTok, aliceId) = await RegisterAsync("alice");
        var (bobTok, bobId) = await RegisterAsync("bob");
        var alice = Authed(aliceTok);
        var bob = Authed(bobTok);

        var famV4 = Guid.NewGuid();
        var famV6 = Guid.NewGuid();
        using (var db = _factory.CreateContext())
        {
            db.RefreshTokens.AddRange(
                new RefreshToken
                {
                    UserId = aliceId, TokenHash = "h1", FamilyId = famV4,
                    ExpiresAt = DateTime.UtcNow.AddDays(1), CreatedAt = DateTime.UtcNow.AddHours(-2),
                    RevokedAt = DateTime.UtcNow.AddHours(-1), Ip = "198.51.100.9", UserAgent = "OldAgent",
                },
                new RefreshToken
                {
                    UserId = aliceId, TokenHash = "h2", FamilyId = famV4,
                    ExpiresAt = DateTime.UtcNow.AddDays(1), CreatedAt = DateTime.UtcNow.AddMinutes(-5),
                    Ip = "203.0.113.87", UserAgent = "SeededAgent/1.0",
                },
                new RefreshToken
                {
                    UserId = aliceId, TokenHash = "h3", FamilyId = famV6,
                    ExpiresAt = DateTime.UtcNow.AddDays(1), CreatedAt = DateTime.UtcNow.AddMinutes(-1),
                    Ip = "2001:db8:abcd:1234:5678:9abc:def0:1111", UserAgent = "V6Agent",
                });
            await db.SaveChangesAsync();
        }

        var sessions = await (await alice.GetAsync("/api/auth/sessions")).Content.ReadFromJsonAsync<JsonElement>();
        var v4 = sessions.EnumerateArray().Single(s => s.GetProperty("id").GetString() == famV4.ToString());
        Assert.Equal("203.0.113.0", v4.GetProperty("ip").GetString());
        Assert.Equal("SeededAgent/1.0", v4.GetProperty("user_agent").GetString());
        var v6 = sessions.EnumerateArray().Single(s => s.GetProperty("id").GetString() == famV6.ToString());
        Assert.Equal("2001:db8:abcd:1234::", v6.GetProperty("ip").GetString());

        // Bob cannot revoke Alice's session.
        var forbidden = await bob.DeleteAsync($"/api/auth/sessions/{famV4}");
        Assert.Equal(HttpStatusCode.NotFound, forbidden.StatusCode);
        _ = bobId;
    }

    [Fact]
    public async Task Sessions_RequireAuth()
    {
        var anon = _factory.CreateClient();
        var res = await anon.GetAsync("/api/auth/sessions");
        Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
    }

    [Fact]
    public async Task Sessions_RevokeClosesFamilySockets()
    {
        var anon = _factory.CreateClient();
        var reg = await anon.PostAsJsonAsync("/api/auth/register", new
        {
            username = "carol", email = "carol@x.com", password = "secret123", password2 = "secret123",
        });
        Assert.Equal(HttpStatusCode.Created, reg.StatusCode);
        var (access1, _) = await LoginAsync(anon, "carol");
        var (access2, _) = await LoginAsync(anon, "carol");
        var client2 = Authed(access2);

        using var ws = await TestWebSocket.ConnectAsync(_factory.Server,
            $"/ws/user/?token={Uri.EscapeDataString(access1)}&client_id=phone");
        Assert.Equal(WebSocketState.Open, ws.State);

        var sessions = await (await client2.GetAsync("/api/auth/sessions")).Content.ReadFromJsonAsync<JsonElement>();
        var other = sessions.EnumerateArray().Single(s => !s.GetProperty("current").GetBoolean());
        var del = await client2.DeleteAsync($"/api/auth/sessions/{other.GetProperty("id").GetString()}");
        Assert.Equal(HttpStatusCode.NoContent, del.StatusCode);

        // The revoked family's user socket is closed server-side.
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var buf = new byte[4096];
        WebSocketReceiveResult? result = null;
        while (!cts.IsCancellationRequested)
        {
            result = await ws.ReceiveAsync(new ArraySegment<byte>(buf), cts.Token);
            if (result.MessageType == WebSocketMessageType.Close) break;
        }
        Assert.NotNull(result);
        Assert.Equal(WebSocketMessageType.Close, result!.MessageType);
    }
}
