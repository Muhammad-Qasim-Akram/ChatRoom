using System.Net;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ChatRoom.Api.BackgroundServices;
using ChatRoom.Api.Data.Entities;
using ChatRoom.Api.Realtime;
using ChatRoom.Api.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace ChatRoom.Tests;

// Phase 1 file sharing: membership, limits, magic-number type checks, download,
// delete/ref_count, WS attachments, and abandoned-upload cleanup.
public class FileSharingTests : IAsyncLifetime
{
    private readonly CustomWebApplicationFactory _factory = new();

    public Task InitializeAsync() { _factory.EnsureDb(); _factory.CleanDatabase(); return Task.CompletedTask; }
    public Task DisposeAsync() { _factory.Dispose(); return Task.CompletedTask; }

    static readonly byte[] PngBytes = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 0 };
    static readonly byte[] MzBytes = { 0x4D, 0x5A, 0x00, 0x00 }; // "MZ" -> executable

    private async Task<(string token, long userId, string username)> RegAsync(string username)
        => await IntegrationHelpers.RegisterAndLoginAsync(_factory, username, $"{username}@x.com", "secret123");

    private async Task<HttpClient> AuthedAsync(string token)
    {
        var c = _factory.CreateClient();
        c.DefaultRequestHeaders.Authorization = new("Bearer", token);
        return c;
    }

    private static async Task<long> CreateRoomAsync(HttpClient client, string name, string type = "public")
    {
        var body = await (await client.PostAsJsonAsync("/api/chat/rooms/", new { name, type }))
            .Content.ReadFromJsonAsync<JsonElement>();
        return body.GetProperty("id").GetInt64();
    }

    // Runs /init, pushes one part's bytes into the fake store, then /complete.
    private async Task<(long UploadId, long FileId)> UploadAsync(HttpClient client, long roomId, string name, string mime, byte[] bytes)
    {
        var init = await (await client.PostAsJsonAsync("/api/files/init", new { name, size = bytes.Length, mime, room_id = roomId }))
            .Content.ReadFromJsonAsync<JsonElement>();
        var uploadId = init.GetProperty("upload_id").GetInt64();

        _factory.Storage.PutPart(_factory.Storage.LastKey!, 1, bytes);

        var completeResponse = await client.PostAsJsonAsync($"/api/files/{uploadId}/complete",
            new { parts = new[] { new { part_number = 1, etag = "etag1" } } });
        Assert.True(completeResponse.IsSuccessStatusCode,
            $"File completion failed ({(int)completeResponse.StatusCode}): {await completeResponse.Content.ReadAsStringAsync()}");
        var complete = await completeResponse.Content.ReadFromJsonAsync<JsonElement>();
        return (uploadId, complete.GetProperty("file_id").GetInt64());
    }

    [Fact]
    public async Task Init_PrivateRoom_NonMember_404()
    {
        var (aliceTok, _, _) = await RegAsync("alice");
        var (carolTok, _, _) = await RegAsync("carol");
        var alice = await AuthedAsync(aliceTok);
        var carol = await AuthedAsync(carolTok);
        var roomId = await CreateRoomAsync(alice, "Secret", "private");

        var res = await carol.PostAsJsonAsync("/api/files/init", new { name = "a.png", size = 10, mime = "image/png", room_id = roomId });
        Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
    }

    [Fact]
    public async Task Complete_OtherUsersUpload_NonMember_404()
    {
        var (aliceTok, _, _) = await RegAsync("alice");
        var (carolTok, _, _) = await RegAsync("carol");
        var alice = await AuthedAsync(aliceTok);
        var carol = await AuthedAsync(carolTok);
        var roomId = await CreateRoomAsync(alice, "Secret", "private");

        var init = await (await alice.PostAsJsonAsync("/api/files/init",
            new { name = "a.bin", size = 4, mime = "application/octet-stream", room_id = roomId }))
            .Content.ReadFromJsonAsync<JsonElement>();
        var uploadId = init.GetProperty("upload_id").GetInt64();
        var parts = await carol.GetAsync($"/api/files/{uploadId}/parts");
        Assert.Equal(HttpStatusCode.NotFound, parts.StatusCode);
        var complete = await carol.PostAsJsonAsync($"/api/files/{uploadId}/complete",
            new { parts = new[] { new { part_number = 1, etag = "e" } } });

        Assert.Equal(HttpStatusCode.NotFound, complete.StatusCode);
    }

    [Fact]
    public async Task Resume_ReturnsUploadedParts_AndPresignsOnlyMissingParts()
    {
        var (token, _, _) = await RegAsync("alice");
        var client = await AuthedAsync(token);
        var roomId = await CreateRoomAsync(client, "G");
        var fileSize = 9L * 1024 * 1024;
        var init = await (await client.PostAsJsonAsync("/api/files/init",
            new { name = "resume.bin", size = fileSize, mime = "application/octet-stream", room_id = roomId }))
            .Content.ReadFromJsonAsync<JsonElement>();
        var uploadId = init.GetProperty("upload_id").GetInt64();
        var partSize = init.GetProperty("part_size").GetInt32();
        var storageKey = _factory.Storage.LastKey!;
        _factory.Storage.PutPart(storageKey, 1, new byte[] { 1, 2, 3 });

        var response = await (await client.PostAsJsonAsync($"/api/files/{uploadId}/resume", new { }))
            .Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal("resume.bin", response.GetProperty("file_name").GetString());
        Assert.Equal(fileSize, response.GetProperty("size").GetInt64());
        Assert.Equal(partSize, response.GetProperty("part_size").GetInt32());
        var uploaded = response.GetProperty("uploaded_parts").EnumerateArray().ToArray();
        Assert.Single(uploaded);
        Assert.Equal(1, uploaded[0].GetProperty("part_number").GetInt32());
        Assert.Equal("etag1", uploaded[0].GetProperty("etag").GetString());
        var missing = response.GetProperty("missing_parts").EnumerateArray().ToArray();
        Assert.Single(missing);
        Assert.Equal(2, missing[0].GetProperty("part_number").GetInt32());
        Assert.Equal($"fake://{storageKey}/2", missing[0].GetProperty("url").GetString());
        Assert.Equal(new[] { 2 }, _factory.Storage.LastPresignedPartNumbers);
    }

    [Fact]
    public async Task Abort_PartiallyUploadedSession_RemovesPartsAndCannotResume()
    {
        var (token, _, _) = await RegAsync("alice");
        var client = await AuthedAsync(token);
        var roomId = await CreateRoomAsync(client, "G");
        var init = await (await client.PostAsJsonAsync("/api/files/init",
            new { name = "cancel.bin", size = 9L * 1024 * 1024, mime = "application/octet-stream", room_id = roomId }))
            .Content.ReadFromJsonAsync<JsonElement>();
        var uploadId = init.GetProperty("upload_id").GetInt64();
        var storageKey = _factory.Storage.LastKey!;
        _factory.Storage.PutPart(storageKey, 1, new byte[] { 1, 2, 3 });

        var abort = await client.PostAsync($"/api/files/{uploadId}/abort", content: null);

        Assert.Equal(HttpStatusCode.OK, abort.StatusCode);
        Assert.False(_factory.Storage.HasUpload(storageKey));
        using (var db = _factory.CreateContext())
        {
            Assert.Equal(FileUploadStatus.Aborted, (await db.FileUploads.FindAsync(uploadId))!.Status);
            Assert.Empty(db.StoredFiles);
        }

        var resume = await client.PostAsJsonAsync($"/api/files/{uploadId}/resume", new { });
        Assert.Equal(HttpStatusCode.BadRequest, resume.StatusCode);
    }

    [Fact]
    public async Task Resume_RequiresUploadOwnerAndRoomAccess()
    {
        var (aliceToken, aliceId, _) = await RegAsync("alice");
        var (bobToken, _, _) = await RegAsync("bob");
        var alice = await AuthedAsync(aliceToken);
        var bob = await AuthedAsync(bobToken);
        var roomId = await CreateRoomAsync(alice, "Secret", "private");
        var init = await (await alice.PostAsJsonAsync("/api/files/init",
            new { name = "resume.bin", size = 10, mime = "application/octet-stream", room_id = roomId }))
            .Content.ReadFromJsonAsync<JsonElement>();
        var uploadId = init.GetProperty("upload_id").GetInt64();

        var otherUserResponse = await bob.PostAsJsonAsync($"/api/files/{uploadId}/resume", new { });
        Assert.Equal(HttpStatusCode.NotFound, otherUserResponse.StatusCode);

        using (var db = _factory.CreateContext())
        {
            var room = await db.Rooms.Include(item => item.RoomMembers).FirstAsync(item => item.Id == roomId);
            var aliceMember = room.RoomMembers.FirstOrDefault(m => m.UserId == aliceId)
                ?? throw new InvalidOperationException();
            db.RoomMembers.Remove(aliceMember);
            await db.SaveChangesAsync();
        }

        var removedMemberResponse = await alice.PostAsJsonAsync($"/api/files/{uploadId}/resume", new { });
        Assert.Equal(HttpStatusCode.NotFound, removedMemberResponse.StatusCode);
    }

    [Fact]
    public async Task Resume_ExpiresAndAbortsSessionsOlderThan24Hours()
    {
        var (token, _, _) = await RegAsync("alice");
        var client = await AuthedAsync(token);
        var roomId = await CreateRoomAsync(client, "G");
        var init = await (await client.PostAsJsonAsync("/api/files/init",
            new { name = "old.bin", size = 10, mime = "application/octet-stream", room_id = roomId }))
            .Content.ReadFromJsonAsync<JsonElement>();
        var uploadId = init.GetProperty("upload_id").GetInt64();
        var storageKey = _factory.Storage.LastKey!;
        Assert.True(_factory.Storage.HasUpload(storageKey));
        using (var db = _factory.CreateContext())
        {
            var upload = await db.FileUploads.FindAsync(uploadId);
            upload!.CreatedAt = DateTime.UtcNow.AddHours(-25);
            await db.SaveChangesAsync();
        }

        var response = await client.PostAsJsonAsync($"/api/files/{uploadId}/resume", new { });

        Assert.Equal(HttpStatusCode.Gone, response.StatusCode);
        Assert.False(_factory.Storage.HasUpload(storageKey));
        using var check = _factory.CreateContext();
        Assert.Equal(FileUploadStatus.Aborted, (await check.FileUploads.FindAsync(uploadId))!.Status);
    }

    [Fact]
    public async Task Init_SizeLimit_Exceeded_400()
    {
        Environment.SetEnvironmentVariable("Storage__Limits__MaxFileSize", "10");
        using var f = new CustomWebApplicationFactory();
        f.EnsureDb();
        try
        {
            var (_, userId, _) = await IntegrationHelpers.RegisterAndLoginAsync(f, "alice", "a@x.com", "secret123");
            var c = f.CreateClient();
            var token = (await (await c.PostAsJsonAsync("/api/auth/login/", new { username = "alice", password = "secret123" }))
                .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("access").GetString()!;
            c.DefaultRequestHeaders.Authorization = new("Bearer", token);

            var room = await (await c.PostAsJsonAsync("/api/chat/rooms/", new { name = "G" })).Content.ReadFromJsonAsync<JsonElement>();
            var roomId = room.GetProperty("id").GetInt64();

            var res = await c.PostAsJsonAsync("/api/files/init", new { name = "big.bin", size = 100, mime = "application/octet-stream", room_id = roomId });
            Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        }
        finally { Environment.SetEnvironmentVariable("Storage__Limits__MaxFileSize", null); }
    }

    [Fact]
    public async Task Complete_ImageMismatch_400()
    {
        var (tok, _, _) = await RegAsync("alice");
        var client = await AuthedAsync(tok);
        var roomId = await CreateRoomAsync(client, "G");

        var res = await client.PostAsJsonAsync("/api/files/init", new { name = "fake.png", size = 5, mime = "image/png", room_id = roomId });
        var uploadId = (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("upload_id").GetInt64();
        _factory.Storage.PutPart(_factory.Storage.LastKey!, 1, Encoding.ASCII.GetBytes("hello"));

        var complete = await client.PostAsJsonAsync($"/api/files/{uploadId}/complete", new { parts = new[] { new { part_number = 1, etag = "e" } } });
        Assert.Equal(HttpStatusCode.BadRequest, complete.StatusCode);
    }

    [Fact]
    public async Task Complete_BlockedExecutable_400()
    {
        var (tok, _, _) = await RegAsync("alice");
        var client = await AuthedAsync(tok);
        var roomId = await CreateRoomAsync(client, "G");

        var init = await (await client.PostAsJsonAsync("/api/files/init", new { name = "evil.exe", size = MzBytes.Length, mime = "application/octet-stream", room_id = roomId }))
            .Content.ReadFromJsonAsync<JsonElement>();
        var uploadId = init.GetProperty("upload_id").GetInt64();
        _factory.Storage.PutPart(_factory.Storage.LastKey!, 1, MzBytes);

        var complete = await client.PostAsJsonAsync($"/api/files/{uploadId}/complete", new { parts = new[] { new { part_number = 1, etag = "e" } } });
        Assert.Equal(HttpStatusCode.BadRequest, complete.StatusCode);
    }

    [Fact]
    public async Task Complete_ValidPng_ReturnsPending()
    {
        var (tok, _, _) = await RegAsync("alice");
        var client = await AuthedAsync(tok);
        var roomId = await CreateRoomAsync(client, "G");

        var (_, fileId) = await UploadAsync(client, roomId, "ok.png", "image/png", PngBytes);
        Assert.True(fileId > 0);

        using var db = _factory.CreateContext();
        var stored = await db.StoredFiles.FirstOrDefaultAsync(f => f.Id == fileId);
        Assert.Equal(StoredFileStatus.Pending, stored!.Status);
        Assert.Equal("image/png", stored.DetectedMime);
        Assert.Equal(0, stored.RefCount);
        Assert.NotNull(stored.ZeroSince);
    }

    [Fact]
    public async Task Complete_SizeMismatch_IsRejectedAndObjectIsNotStored()
    {
        var (token, _, _) = await RegAsync("alice");
        var client = await AuthedAsync(token);
        var roomId = await CreateRoomAsync(client, "G");
        var init = await (await client.PostAsJsonAsync("/api/files/init",
            new { name = "ok.png", size = PngBytes.Length, mime = "image/png", room_id = roomId }))
            .Content.ReadFromJsonAsync<JsonElement>();
        var uploadId = init.GetProperty("upload_id").GetInt64();
        _factory.Storage.PutPart(_factory.Storage.LastKey!, 1, PngBytes.Concat(new byte[] { 1 }).ToArray());

        var response = await client.PostAsJsonAsync($"/api/files/{uploadId}/complete",
            new { parts = new[] { new { part_number = 1, etag = "e" } } });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using var db = _factory.CreateContext();
        Assert.Equal(FileUploadStatus.Aborted, (await db.FileUploads.FindAsync(uploadId))!.Status);
        Assert.Empty(db.StoredFiles);
    }

    [Fact]
    public async Task Download_NonMember_404_Member_200()
    {
        var (aliceTok, aliceId, _) = await RegAsync("alice");
        var (carolTok, _, _) = await RegAsync("carol");
        var alice = await AuthedAsync(aliceTok);
        var carol = await AuthedAsync(carolTok);
        var roomId = await CreateRoomAsync(alice, "Secret", "private");

        var (_, fileId) = await UploadAsync(alice, roomId, "ok.png", "image/png", PngBytes);

        long attachmentId;
        using (var db = _factory.CreateContext())
        {
            var msg = new Message { RoomId = roomId, SenderId = aliceId, Content = "x", Timestamp = DateTime.UtcNow };
            db.Messages.Add(msg);
            await db.SaveChangesAsync();
            var att = new MessageAttachment { MessageId = msg.Id, FileId = fileId, OriginalName = "ok.png", Kind = "image" };
            db.MessageAttachments.Add(att);
            await db.SaveChangesAsync();
            attachmentId = att.Id;
        }

        var carolDl = await carol.GetAsync($"/api/files/{attachmentId}/download");
        Assert.Equal(HttpStatusCode.NotFound, carolDl.StatusCode);

        var aliceDl = await alice.GetAsync($"/api/files/{attachmentId}/download");
        Assert.Equal(HttpStatusCode.OK, aliceDl.StatusCode);
        var body = await aliceDl.Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(string.IsNullOrEmpty(body.GetProperty("url").GetString()));

        var preview = await alice.GetAsync($"/api/files/{attachmentId}/thumbnail");
        Assert.Equal(HttpStatusCode.OK, preview.StatusCode);
        Assert.StartsWith("fake://inline/", (await preview.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("url").GetString());
    }

    [Fact]
    public async Task Delete_SenderOnly_Idempotent_RefCount()
    {
        var (aliceTok, aliceId, _) = await RegAsync("alice");
        var (bobTok, _, _) = await RegAsync("bob");
        var alice = await AuthedAsync(aliceTok);
        var bob = await AuthedAsync(bobTok);
        var roomId = await CreateRoomAsync(alice, "G");
        var (_, fileId) = await UploadAsync(alice, roomId, "ok.png", "image/png", PngBytes);

        long messageId;
        using (var db = _factory.CreateContext())
        {
            var msg = new Message { RoomId = roomId, SenderId = aliceId, Content = "x", Timestamp = DateTime.UtcNow };
            db.Messages.Add(msg);
            await db.SaveChangesAsync();
            db.MessageAttachments.Add(new MessageAttachment { MessageId = msg.Id, FileId = fileId, OriginalName = "ok.png", Kind = "image" });
            var stored = await db.StoredFiles.FirstOrDefaultAsync(f => f.Id == fileId);
            stored!.RefCount = 1;
            stored.ZeroSince = null;
            await db.SaveChangesAsync();
            messageId = msg.Id;
        }

        // Non-sender cannot delete.
        var forbidden = await bob.DeleteAsync($"/api/chat/messages/{messageId}");
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);

        // Sender deletes (hard delete); ref_count drops to 0.
        var deleteStartedAt = DateTime.UtcNow;
        var del = await alice.DeleteAsync($"/api/chat/messages/{messageId}?forEveryone=true");
        Assert.Equal(HttpStatusCode.OK, del.StatusCode);
        using (var db = _factory.CreateContext())
        {
            var stored = await db.StoredFiles.FirstOrDefaultAsync(f => f.Id == fileId);
            Assert.Equal(0, stored!.RefCount);
            Assert.True(stored.ZeroSince >= deleteStartedAt);
            Assert.Empty(db.MessageAttachments.Where(a => a.MessageId == messageId));
        }

        // Second delete is a no-op (idempotent).
        var again = await alice.DeleteAsync($"/api/chat/messages/{messageId}");
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
    }

[Fact]
    public async Task Ws_RealSocket_Attachments_MessageDeleted_AttachmentRemoved()
    {
        var (aliceTok, _, _) = await RegAsync("alice");
        var alice = await AuthedAsync(aliceTok);
        var room = await (await alice.PostAsJsonAsync("/api/chat/rooms/", new { name = "G" })).Content.ReadFromJsonAsync<JsonElement>();
        var roomId = room.GetProperty("id").GetInt64();
        var slug = room.GetProperty("slug").GetString()!;

        // Upload a valid PNG but LIE about its hash so verification rejects it later.
        var claimed = Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes("different"))).ToLowerInvariant();
        var init = await (await alice.PostAsJsonAsync("/api/files/init",
            new { name = "a.png", size = PngBytes.Length, mime = "image/png", room_id = roomId, sha256 = claimed }))
            .Content.ReadFromJsonAsync<JsonElement>();
        var uploadId = init.GetProperty("upload_id").GetInt64();
        _factory.Storage.PutPart(_factory.Storage.LastKey!, 1, PngBytes);
        var complete = await (await alice.PostAsJsonAsync($"/api/files/{uploadId}/complete",
            new { parts = new[] { new { part_number = 1, etag = "e" } } })).Content.ReadFromJsonAsync<JsonElement>();
        var fileId = complete.GetProperty("file_id").GetInt64();

        // Real WebSocket via TestServer.
        var path = $"/ws/chat/{slug}/?token={Uri.EscapeDataString(aliceTok)}";
        using var socket = await TestWebSocket.ConnectAsync(_factory.Server, path);

        // 1) message frame with attachments.
        await TestWebSocket.SendAsync(socket, JsonSerializer.Serialize(new
        {
            type = "message",
            message = "hi",
            attachments = new[] { new { upload_id = uploadId, name = "a.png" } },
        }));
        var msgFrame = await TestWebSocket.ReceiveTypeAsync(socket, "message");
        var atts = msgFrame.GetProperty("attachments");
        Assert.Equal(1, atts.GetArrayLength());
        Assert.Equal("a.png", atts[0].GetProperty("name").GetString());
        var messageId = msgFrame.GetProperty("message_id").GetInt64();
        var attachmentId = atts[0].GetProperty("id").GetInt64();

        using (var db = _factory.CreateContext())
        {
            var stored = await db.StoredFiles.AsNoTracking().FirstOrDefaultAsync(f => f.Id == fileId);
            Assert.Equal(1, stored!.RefCount);
            Assert.Null(stored.ZeroSince);
        }

        var history = await (await alice.GetAsync($"/api/chat/rooms/{slug}/"))
            .Content.ReadFromJsonAsync<JsonElement>();
        var historyAttachments = history.GetProperty("recent_messages")[0].GetProperty("attachments");
        Assert.Equal(1, historyAttachments.GetArrayLength());
        Assert.Equal(attachmentId, historyAttachments[0].GetProperty("id").GetInt64());

        // 2) attachment_removed frame after verification rejects the file.
        using (var scope = _factory.Services.CreateScope())
        {
            var verify = scope.ServiceProvider.GetServices<IHostedService>().OfType<FileVerificationService>().First();
            await verify.RunOnceAsync(CancellationToken.None);
        }
        var removed = await TestWebSocket.ReceiveTypeAsync(socket, "attachment_removed");
        Assert.Equal(attachmentId, removed.GetProperty("attachment_id").GetInt64());

        // 3) message_deleted frame after the sender deletes the message.
        var del = await alice.DeleteAsync($"/api/chat/messages/{messageId}?forEveryone=true");
        Assert.Equal(HttpStatusCode.OK, del.StatusCode);
        var deleted = await TestWebSocket.ReceiveTypeAsync(socket, "message_deleted");
        Assert.Equal(messageId, deleted.GetProperty("message_id").GetInt64());
    }

    [Fact]
    public async Task Cleanup_AbandonsOldUploads_AndUnsentFiles()
    {
        var (tok, userId, _) = await RegAsync("alice");
        var client = await AuthedAsync(tok);
        var roomId = await CreateRoomAsync(client, "G");
        var init = await (await client.PostAsJsonAsync("/api/files/init",
           new { name = "abandoned.bin", size = 5, mime = "application/octet-stream", room_id = roomId }))
           .Content.ReadFromJsonAsync<JsonElement>();
        var uploadId = init.GetProperty("upload_id").GetInt64();
        var uploadKey = _factory.Storage.LastKey!;
        Assert.True(_factory.Storage.HasUpload(uploadKey));
        using (var db = _factory.CreateContext())
        {
           var upload = await db.FileUploads.FindAsync(uploadId);
           Assert.NotNull(upload);
           Assert.Equal(userId, upload!.UserId);
           upload.CreatedAt = DateTime.UtcNow.AddHours(-25);
           db.StoredFiles.Add(new StoredFile
            {
                Sha256 = "abc", Size = 5, DetectedMime = "image/png", StorageKey = "k2",
                Status = StoredFileStatus.Pending, RefCount = 0,
                ZeroSince = DateTime.UtcNow.AddHours(-25), CreatedAt = DateTime.UtcNow.AddHours(-25),
            });
           db.StoredFiles.Add(new StoredFile
           {
               Sha256 = "recent", Size = 5, DetectedMime = "image/png", StorageKey = "k3",
               Status = StoredFileStatus.Pending, RefCount = 0,
               ZeroSince = DateTime.UtcNow, CreatedAt = DateTime.UtcNow.AddHours(-25),
           });
           db.StoredFiles.Add(new StoredFile
           {
               Sha256 = "referenced", Size = 5, DetectedMime = "image/png", StorageKey = "k4",
               Status = StoredFileStatus.Verified, RefCount = 1,
               ZeroSince = null, CreatedAt = DateTime.UtcNow.AddHours(-25),
           });
            await db.SaveChangesAsync();
        }
       _factory.Storage.PutObject("k2", new byte[] { 1 });
       _factory.Storage.PutObject("k3", new byte[] { 1 });
       _factory.Storage.PutObject("k4", new byte[] { 1 });

        using var scope = _factory.Services.CreateScope();
        var cleanup = scope.ServiceProvider.GetServices<IHostedService>().OfType<UploadCleanupService>().First();
        await cleanup.CleanupOnceAsync(CancellationToken.None);

        using var db2 = _factory.CreateContext();
        Assert.All(db2.FileUploads, u => Assert.Equal(FileUploadStatus.Aborted, u.Status));
        Assert.False(_factory.Storage.HasUpload(uploadKey));
        Assert.DoesNotContain(db2.StoredFiles, f => f.StorageKey == "k2");
        Assert.Contains(db2.StoredFiles, f => f.StorageKey == "k3");
        Assert.Contains(db2.StoredFiles, f => f.StorageKey == "k4");
        Assert.False(_factory.Storage.HasObject("k2"));
        Assert.True(_factory.Storage.HasObject("k3"));
        Assert.True(_factory.Storage.HasObject("k4"));
    }

    [Fact]
    public async Task Cleanup_RetainsStoredFile_WhenObjectDeleteFails()
    {
        var (tok, _, _) = await RegAsync("alice");
        using var client = await AuthedAsync(tok);
        var roomId = await CreateRoomAsync(client, "G");
        const string key = "delete-fails";
        using (var db = _factory.CreateContext())
        {
            db.StoredFiles.Add(new StoredFile
            {
                Sha256 = "old", Size = 1, DetectedMime = "application/octet-stream",
                StorageKey = key, Status = StoredFileStatus.Verified, RefCount = 0,
                ZeroSince = DateTime.UtcNow.AddHours(-25), CreatedAt = DateTime.UtcNow.AddHours(-25),
            });
            await db.SaveChangesAsync();
        }
        _factory.Storage.PutObject(key, new byte[] { 1 });
        _factory.Storage.FailDeletes = true;

        using var scope = _factory.Services.CreateScope();
        var cleanup = scope.ServiceProvider.GetServices<IHostedService>().OfType<UploadCleanupService>().First();
        await cleanup.CleanupOnceAsync(CancellationToken.None);

        using var db2 = _factory.CreateContext();
        Assert.Contains(db2.StoredFiles, f => f.StorageKey == key);
        Assert.True(_factory.Storage.HasObject(key));
    }
}