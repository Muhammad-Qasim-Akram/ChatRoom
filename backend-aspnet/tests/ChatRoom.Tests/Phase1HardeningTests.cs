using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using ChatRoom.Api.Data;
using ChatRoom.Api.Data.Entities;
using ChatRoom.Api.Files;
using ChatRoom.Api.Realtime;
using ChatRoom.Api.Services;
using ChatRoom.Api.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SkiaSharp;
using Xunit;

namespace ChatRoom.Tests;

// Phase 1 hardening: profile gating, per-recipient read receipts, endpoint rate
// limits, EXIF stripping, room-delete refcounts, message length/rate limits,
// reaction allowlist.
public class Phase1HardeningTests : IAsyncLifetime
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

    private static byte[] MakePng()
    {
        using var bmp = new SKBitmap(20, 20);
        using var img = SKImage.FromBitmap(bmp);
        using var data = img.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    [Fact]
    public async Task ProfileGating_NonDiscoverableStranger404_CoMemberAndSelf200_SearchStillMinimal()
    {
        var (aliceTok, _, _) = await IntegrationHelpers.RegisterAndLoginAsync(_factory, "alice", "a@x.com", "secret123", configureSettings: false);
        var (bobTok, _, _) = await IntegrationHelpers.RegisterAndLoginAsync(_factory, "bob", "b@x.com", "secret123", configureSettings: false);
        var (carolTok, _, _) = await IntegrationHelpers.RegisterAndLoginAsync(_factory, "carol", "c@x.com", "secret123", configureSettings: false);
        var alice = Authed(aliceTok);
        var bob = Authed(bobTok);
        var carol = Authed(carolTok);
        // Give everyone permissive group settings so room creation works.
        foreach (var c in new[] { alice, bob, carol })
            await c.PutAsJsonAsync("/api/chat/settings", new { add_to_groups = "everyone", require_message_approval = false });

        // Alice + carol share a public room (bob does not).
        var created = await alice.PostAsJsonAsync("/api/chat/rooms/", new { name = "Gated Club", members = new[] { "carol" } });
        created.EnsureSuccessStatusCode();

        await alice.PutAsJsonAsync("/api/chat/settings", new { discoverable = false });

        // Stranger: full profile hidden behind 404.
        var stranger = await bob.GetAsync("/api/chat/profile/alice/");
        Assert.Equal(HttpStatusCode.NotFound, stranger.StatusCode);

        // Co-member (shared room): visible.
        var coMember = await carol.GetAsync("/api/chat/profile/alice/");
        Assert.Equal(HttpStatusCode.OK, coMember.StatusCode);

        // Self: visible.
        var self = await alice.GetAsync("/api/chat/profile/alice/");
        Assert.Equal(HttpStatusCode.OK, self.StatusCode);

        // Exact-username search still returns the minimal result for the stranger.
        var search = await (await bob.GetAsync("/api/chat/users/search/?q=alice"))
            .Content.ReadFromJsonAsync<JsonElement>();
        var hit = search.EnumerateArray().FirstOrDefault(e => e.GetProperty("username").GetString() == "alice");
        Assert.Equal(JsonValueKind.Object, hit.ValueKind);
        Assert.False(hit.TryGetProperty("email", out _));
    }

    [Fact]
    public async Task ReactionNotAllowed_Rest400_Allowed201()
    {
        var (aliceTok, aliceId, _) = await IntegrationHelpers.RegisterAndLoginAsync(_factory, "alice", "a@x.com", "secret123");
        var (bobTok, bobId, _) = await IntegrationHelpers.RegisterAndLoginAsync(_factory, "bob", "b@x.com", "secret123");
        var alice = Authed(aliceTok);
        _ = bobTok;

        var created = await alice.PostAsJsonAsync("/api/chat/rooms/", new { name = "React Room", members = new[] { "bob" } });
        created.EnsureSuccessStatusCode();
        var roomId = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt64();

        long msgId;
        using (var db = _factory.CreateContext())
        {
            var msg = new Message { RoomId = roomId, SenderId = bobId, Content = "hi", Timestamp = DateTime.UtcNow };
            db.Messages.Add(msg);
            await db.SaveChangesAsync();
            msgId = msg.Id;
        }

        var bad = await alice.PostAsJsonAsync($"/api/chat/messages/{msgId}/react/", new { emoji = "💥" });
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        Assert.Equal("emoji_not_allowed", (await bad.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());

        var good = await alice.PostAsJsonAsync($"/api/chat/messages/{msgId}/react/", new { emoji = "👍" });
        Assert.Equal(HttpStatusCode.Created, good.StatusCode);
        _ = aliceId;
    }

    [Fact]
    public async Task RoomDelete_DecrementsAttachmentRefCounts()
    {
        var (aliceTok, aliceId, _) = await IntegrationHelpers.RegisterAndLoginAsync(_factory, "alice", "a@x.com", "secret123");
        var alice = Authed(aliceTok);

        var created = await alice.PostAsJsonAsync("/api/chat/rooms/", new { name = "Del Room" });
        created.EnsureSuccessStatusCode();
        var createdBody = await created.Content.ReadFromJsonAsync<JsonElement>();
        var roomId = createdBody.GetProperty("id").GetInt64();
        var slug = createdBody.GetProperty("slug").GetString()!;

        long fileId;
        using (var db = _factory.CreateContext())
        {
            var file = new StoredFile
            {
                Sha256 = Convert.ToHexString(SHA256.HashData(new byte[] { 9 })).ToLowerInvariant(),
                Size = 10, DetectedMime = "text/plain", StorageKey = "k1",
                Status = StoredFileStatus.Verified, RefCount = 2, ZeroSince = null, CreatedAt = DateTime.UtcNow,
            };
            db.StoredFiles.Add(file);
            await db.SaveChangesAsync();
            fileId = file.Id;
            var msg = new Message { RoomId = roomId, SenderId = aliceId, Content = "x", Timestamp = DateTime.UtcNow };
            db.Messages.Add(msg);
            await db.SaveChangesAsync();
            db.MessageAttachments.Add(new MessageAttachment { MessageId = msg.Id, FileId = fileId, OriginalName = "f.txt", Kind = "file" });
            await db.SaveChangesAsync();
        }

        var del = await alice.DeleteAsync($"/api/chat/rooms/{slug}/");
        Assert.Equal(HttpStatusCode.NoContent, del.StatusCode);

        using var verify = _factory.CreateContext();
        var stored = await verify.StoredFiles.AsNoTracking().FirstAsync(f => f.Id == fileId);
        Assert.Equal(1, stored.RefCount);
        Assert.Null(stored.ZeroSince);
    }

    [Fact]
    public async Task DirectLeaveDecrementsRefCountsAndDeletesRoom()
    {
        var (aliceTok, aliceId, _) = await IntegrationHelpers.RegisterAndLoginAsync(_factory, "alice", "a@x.com", "secret123");
        var (bobTok, bobId, _) = await IntegrationHelpers.RegisterAndLoginAsync(_factory, "bob", "b@x.com", "secret123");
        var alice = Authed(aliceTok);
        var bob = Authed(bobTok);

        var created = await alice.PostAsJsonAsync("/api/chat/rooms/", new { members = new[] { "bob" } });
        created.EnsureSuccessStatusCode();
        var body = await created.Content.ReadFromJsonAsync<JsonElement>();
        var roomId = body.GetProperty("id").GetInt64();
        var slug = body.GetProperty("slug").GetString()!;

        long fileId;
        using (var db = _factory.CreateContext())
        {
            var file = new StoredFile
            {
                Sha256 = Convert.ToHexString(SHA256.HashData(new byte[] { 7 })).ToLowerInvariant(),
                Size = 10, DetectedMime = "text/plain", StorageKey = "k2",
                Status = StoredFileStatus.Verified, RefCount = 1, ZeroSince = null, CreatedAt = DateTime.UtcNow,
            };
            db.StoredFiles.Add(file);
            await db.SaveChangesAsync();
            fileId = file.Id;
            var msg = new Message { RoomId = roomId, SenderId = aliceId, Content = "x", Timestamp = DateTime.UtcNow };
            db.Messages.Add(msg);
            await db.SaveChangesAsync();
            db.MessageAttachments.Add(new MessageAttachment { MessageId = msg.Id, FileId = fileId, OriginalName = "f.txt", Kind = "file" });
            await db.SaveChangesAsync();
        }

        var leave = await bob.PostAsync($"/api/chat/rooms/{slug}/leave/", null);
        Assert.Equal(HttpStatusCode.NoContent, leave.StatusCode);

        using var verify = _factory.CreateContext();
        Assert.False(await verify.Rooms.AsNoTracking().AnyAsync(r => r.Id == roomId));
        var stored = await verify.StoredFiles.AsNoTracking().FirstAsync(f => f.Id == fileId);
        Assert.Equal(0, stored.RefCount);
        Assert.NotNull(stored.ZeroSince);
        _ = bobId;
    }

    [Fact]
    public async Task Avatar_IsReencodedMetadataStrippedCopy()
    {
        var (aliceTok, aliceId, _) = await IntegrationHelpers.RegisterAndLoginAsync(_factory, "alice", "a@x.com", "secret123");
        var alice = Authed(aliceTok);

        var png = MakePng();
        _factory.Storage.PutObject("avatar-original", png);

        var roomCreated = await alice.PostAsJsonAsync("/api/chat/rooms/", new { name = "Avatar Room" });
        roomCreated.EnsureSuccessStatusCode();
        var roomId = (await roomCreated.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt64();

        long origFileId;
        using (var db = _factory.CreateContext())
        {
            var file = new StoredFile
            {
                Sha256 = Convert.ToHexString(SHA256.HashData(png)).ToLowerInvariant(),
                Size = png.Length, DetectedMime = "image/png", StorageKey = "avatar-original",
                Status = StoredFileStatus.Verified, RefCount = 0, ZeroSince = DateTime.UtcNow, CreatedAt = DateTime.UtcNow,
            };
            db.StoredFiles.Add(file);
            await db.SaveChangesAsync();
            origFileId = file.Id;
            db.FileUploads.Add(new FileUpload
            {
                UserId = aliceId, RoomId = roomId, StorageKey = "avatar-original", StorageUploadId = "u1",
                OriginalName = "a.png", Sha256 = file.Sha256, Size = png.Length,
                DetectedMime = "image/png", Status = FileUploadStatus.Completed, FileId = file.Id, CreatedAt = DateTime.UtcNow,
            });
            await db.SaveChangesAsync();
        }

        var patch = await alice.PatchAsJsonAsync("/api/chat/profile/me/", new { avatar_file_id = origFileId });
        Assert.Equal(HttpStatusCode.OK, patch.StatusCode);

        using var verify = _factory.CreateContext();
        var user = await verify.Users.AsNoTracking().FirstAsync(u => u.Id == aliceId);
        Assert.NotNull(user.AvatarFileId);
        Assert.NotEqual(origFileId, user.AvatarFileId!.Value);
        var stripped = await verify.StoredFiles.AsNoTracking().FirstAsync(f => f.Id == user.AvatarFileId.Value);
        Assert.Equal("image/webp", stripped.DetectedMime);

        var obj = await _factory.Storage.OpenReadAsync(stripped.StorageKey, CancellationToken.None);
        using var ms = new MemoryStream();
        await obj.Stream.CopyToAsync(ms);
        Assert.NotEqual(png, ms.ToArray());
    }

    [Fact]
    public async Task Thumbnail_OnDemand_GeneratesStrippedCopyInsteadOfServingOriginal()
    {
        var (aliceTok, aliceId, _) = await IntegrationHelpers.RegisterAndLoginAsync(_factory, "alice", "a@x.com", "secret123");
        var alice = Authed(aliceTok);

        var png = MakePng();
        _factory.Storage.PutObject("chat-image-original", png);

        var created = await alice.PostAsJsonAsync("/api/chat/rooms/", new { name = "Thumb Room" });
        created.EnsureSuccessStatusCode();
        var roomId = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt64();

        long attId;
        long origFileId;
        using (var db = _factory.CreateContext())
        {
            var file = new StoredFile
            {
                Sha256 = Convert.ToHexString(SHA256.HashData(png)).ToLowerInvariant(),
                Size = png.Length, DetectedMime = "image/png", StorageKey = "chat-image-original",
                Status = StoredFileStatus.Verified, RefCount = 1, ZeroSince = null, CreatedAt = DateTime.UtcNow,
            };
            db.StoredFiles.Add(file);
            await db.SaveChangesAsync();
            origFileId = file.Id;
            var msg = new Message { RoomId = roomId, SenderId = aliceId, Content = "x", Timestamp = DateTime.UtcNow };
            db.Messages.Add(msg);
            await db.SaveChangesAsync();
            var att = new MessageAttachment { MessageId = msg.Id, FileId = file.Id, OriginalName = "a.png", Kind = "image" };
            db.MessageAttachments.Add(att);
            await db.SaveChangesAsync();
            attId = att.Id;
        }

        var thumb = await alice.GetAsync($"/api/files/{attId}/thumbnail/");
        Assert.Equal(HttpStatusCode.OK, thumb.StatusCode);

        using var verify = _factory.CreateContext();
        var attAfter = await verify.MessageAttachments.AsNoTracking().FirstAsync(a => a.Id == attId);
        Assert.NotNull(attAfter.ThumbnailFileId);
        Assert.NotEqual(origFileId, attAfter.ThumbnailFileId!.Value);
        var thumbFile = await verify.StoredFiles.AsNoTracking().FirstAsync(f => f.Id == attAfter.ThumbnailFileId.Value);
        Assert.Equal("image/webp", thumbFile.DetectedMime);
    }
}

// Unit tests for Phase 1 items 2 & 6 & 7 (WS paths), via direct service calls.
public class Phase1UnitTests
{
    private sealed class CapturingManager : IRoomConnectionManager
    {
        public List<(string Group, List<long> UserIds, string Json)> Sends { get; } = new();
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
            Sends.Add((group, userIds.ToList(), json));
            return Task.CompletedTask;
        }
        public Task CloseAllForUserAsync(long userId, CancellationToken ct) => Task.CompletedTask;
        public Task CloseAllForUserExceptAsync(long userId, string? exceptClientId, CancellationToken ct) => Task.CompletedTask;
        public Task CloseAllForUserFamilyAsync(long userId, string familyId, CancellationToken ct) => Task.CompletedTask;
    }

    private static async Task<(AppDbContext db, User a, User b, User c, Room room)> SeedAsync()
    {
        var (db, _) = await TestDb.NewAsync();
        var a = new User { Username = "alice", NormalizedUsername = "alice", Email = "alice@test.com", NormalizedEmail = "alice@test.com", Password = "x", DateJoined = DateTime.UtcNow, IsActive = true };
        var b = new User { Username = "bob", NormalizedUsername = "bob", Email = "bob@test.com", NormalizedEmail = "bob@test.com", Password = "x", DateJoined = DateTime.UtcNow, IsActive = true };
        var c = new User { Username = "carol", NormalizedUsername = "carol", Email = "carol@test.com", NormalizedEmail = "carol@test.com", Password = "x", DateJoined = DateTime.UtcNow, IsActive = true };
        db.Users.AddRange(a, b, c);
        await db.SaveChangesAsync();
        var room = new Room { Name = "General", Slug = "general", CreatedAt = DateTime.UtcNow, RoomType = RoomTypes.Public, CreatedBy = a.Id };
        room.RoomMembers.Add(new RoomMember { User = a, Role = RoomRoles.Owner, JoinedAt = DateTime.UtcNow });
        room.RoomMembers.Add(new RoomMember { User = b, Role = RoomRoles.Member, JoinedAt = DateTime.UtcNow });
        room.RoomMembers.Add(new RoomMember { User = c, Role = RoomRoles.Member, JoinedAt = DateTime.UtcNow });
        db.Rooms.Add(room);
        await db.SaveChangesAsync();
        return (db, a, b, c, room);
    }

    private static RealtimeService Realtime(AppDbContext db, MessagesOptions? messages = null) =>
        new(db, new RoomAccessService(db), new WebSocketRoomConnectionManager(), new WebSocketUserConnectionManager(),
            Options.Create(new StorageOptions()),
            new FakeFileStorage(),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<RealtimeService>.Instance,
            new FakeRobotService(),
            messages is null ? null : Options.Create(messages));

    [Fact]
    public async Task MarkRead_ReceiptsFilteredPerRecipient()
    {
        var (db, a, b, c, room) = await SeedAsync();
        // alice (reader) allows sending; bob allows receiving; carol opts out of receiving.
        db.UserSettings.Add(new UserSettings { UserId = a.Id, ReadReceipts = true, UpdatedAt = DateTime.UtcNow });
        db.UserSettings.Add(new UserSettings { UserId = b.Id, ReadReceipts = true, UpdatedAt = DateTime.UtcNow });
        db.UserSettings.Add(new UserSettings { UserId = c.Id, ReadReceipts = false, UpdatedAt = DateTime.UtcNow });
        await db.SaveChangesAsync();

        var msg = new Message { RoomId = room.Id, SenderId = b.Id, Content = "hi", Timestamp = DateTime.UtcNow };
        db.Messages.Add(msg);
        await db.SaveChangesAsync();

        var rooms = new CapturingManager();
        var svc = new RoomsService(db, new RoomAccessService(db), new WebSocketUserConnectionManager(),
            new PrivacyPolicy(db), rooms, Options.Create(new RoomsOptions()), new ThumbnailService(new FakeFileStorage()));
        var res = await svc.MarkReadAsync(a.Id, "general", msg.Id, CancellationToken.None);
        Assert.NotNull(res);

        var send = Assert.Single(rooms.Sends);
        Assert.Contains(a.Id, send.UserIds);
        Assert.Contains(b.Id, send.UserIds);
        Assert.DoesNotContain(c.Id, send.UserIds);
        Assert.Contains("\"type\":\"messages_read\"", send.Json);
    }

    [Fact]
    public async Task SaveMessage_TooLong_RejectedWithTooLongCode()
    {
        var (db, a, _, _, room) = await SeedAsync();
        var svc = Realtime(db, new MessagesOptions { MaxLength = 5 });
        var frame = await svc.SaveMessageAsync(a, room, "123456", Array.Empty<IncomingAttachment>(), CancellationToken.None, "c1");
        Assert.Contains("\"code\":\"too_long\"", frame);
        Assert.Equal(0, await db.Messages.CountAsync());
    }

    [Fact]
    public async Task SaveMessage_RateLimited_AfterBurst()
    {
        var (db, a, _, _, room) = await SeedAsync();
        var svc = Realtime(db);
        string? frame = null;
        for (var i = 0; i < 21; i++)
            frame = await svc.SaveMessageAsync(a, room, "x", Array.Empty<IncomingAttachment>(), CancellationToken.None, $"c{i}");
        Assert.Contains("\"code\":\"rate_limited\"", frame);
        Assert.Contains("\"retry_after_seconds\":", frame);
        Assert.Equal(20, await db.Messages.CountAsync());
    }

    [Fact]
    public async Task ToggleReaction_NotAllowedEmoji_ReturnsErrorAction()
    {
        var (db, a, _, _, room) = await SeedAsync();
        var svc = Realtime(db);
        await svc.SaveMessageAsync(a, room, "x", Array.Empty<IncomingAttachment>(), CancellationToken.None);
        var messageId = await db.Messages.Select(m => m.Id).FirstAsync();

        var frame = await svc.ToggleReactionAsync(a, room, messageId, "💥", CancellationToken.None);
        Assert.Contains("\"action\":\"error\"", frame);
        Assert.Contains("\"code\":\"emoji_not_allowed\"", frame);
        Assert.Equal(0, await db.MessageReactions.CountAsync());
    }
}

// Phase 1 item 3: per-user rate limits on search + profile lookup (env-configured,
// same pattern as RoomsLimitsTests).
public class Phase1RateLimitTests : IAsyncLifetime
{
    private CustomWebApplicationFactory _factory = null!;

    public async Task InitializeAsync()
    {
        Environment.SetEnvironmentVariable("Rooms__Search__PermitLimit", "2");
        Environment.SetEnvironmentVariable("Rooms__Profile__PermitLimit", "2");
        _factory = new CustomWebApplicationFactory();
        _factory.EnsureDb();
        await Task.CompletedTask;
    }

    public Task DisposeAsync()
    {
        _factory.Dispose();
        Environment.SetEnvironmentVariable("Rooms__Search__PermitLimit", null);
        Environment.SetEnvironmentVariable("Rooms__Profile__PermitLimit", null);
        return Task.CompletedTask;
    }

    private HttpClient Authed(string token)
    {
        var c = _factory.CreateClient();
        c.DefaultRequestHeaders.Authorization = new("Bearer", token);
        return c;
    }

    [Fact]
    public async Task Search_RateLimited_AfterPermitLimit()
    {
        var (aliceTok, _, _) = await IntegrationHelpers.RegisterAndLoginAsync(_factory, "alice", "a@x.com", "secret123");
        var alice = Authed(aliceTok);
        Assert.Equal(HttpStatusCode.OK, (await alice.GetAsync("/api/chat/users/search/?q=al")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await alice.GetAsync("/api/chat/users/search/?q=al")).StatusCode);
        var third = await alice.GetAsync("/api/chat/users/search/?q=al");
        Assert.Equal(HttpStatusCode.TooManyRequests, third.StatusCode);
        Assert.Equal("rate_limited", (await third.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());
    }

    [Fact]
    public async Task ProfileLookup_RateLimited_AfterPermitLimit()
    {
        var (aliceTok, _, _) = await IntegrationHelpers.RegisterAndLoginAsync(_factory, "alice", "a@x.com", "secret123");
        await IntegrationHelpers.RegisterAndLoginAsync(_factory, "bob", "b@x.com", "secret123");
        var alice = Authed(aliceTok);
        Assert.Equal(HttpStatusCode.OK, (await alice.GetAsync("/api/chat/profile/bob/")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await alice.GetAsync("/api/chat/profile/bob/")).StatusCode);
        var third = await alice.GetAsync("/api/chat/profile/bob/");
        Assert.Equal(HttpStatusCode.TooManyRequests, third.StatusCode);
        Assert.Equal("rate_limited", (await third.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());
    }
}
