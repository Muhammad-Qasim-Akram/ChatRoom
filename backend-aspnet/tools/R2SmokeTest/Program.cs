using System.Net;
using System.Net.Http.Headers;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Amazon.S3;
using Amazon.S3.Model;
using Amazon.Runtime;
using ChatRoom.Api.Data;
using ChatRoom.Api.Data.Entities;
using ChatRoom.Api.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

const string apiBase = "http://localhost:5086";
const string bucketExpected = "chatroom-buc";
const string prefix = "r2-smoke-20261207-1554-f37a129c/";

var configuration = new ConfigurationBuilder()
    .AddUserSecrets("chatroom-api-local")
    .AddEnvironmentVariables()
    .Build();
var storageOptions = configuration.GetSection("Storage").Get<StorageOptions>()
    ?? throw new InvalidOperationException("Storage configuration is missing");
var connectionString = configuration.GetConnectionString("Default")
    ?? throw new InvalidOperationException("Database configuration is missing");

if (!string.Equals(storageOptions.Bucket, bucketExpected, StringComparison.Ordinal))
    throw new InvalidOperationException("Configured bucket does not match chatroom-buc; refusing the test");

storageOptions.KeyPrefix = prefix;
var endpoint = string.IsNullOrWhiteSpace(storageOptions.ServiceUrl)
    ? storageOptions.Endpoint
    : storageOptions.ServiceUrl;
var region = storageOptions.Region.StartsWith("s3.", StringComparison.Ordinal)
    ? storageOptions.Region[3..]
    : storageOptions.Region;
var s3Config = new AmazonS3Config
{
    ServiceURL = endpoint,
    ForcePathStyle = true,
    AuthenticationRegion = region,
};
using var loggerFactory = LoggerFactory.Create(builder =>
    builder.AddConsole().SetMinimumLevel(LogLevel.Warning));
var storage = new S3FileStorage(Options.Create(storageOptions), loggerFactory.CreateLogger<S3FileStorage>());
using var s3 = new AmazonS3Client(storageOptions.AccessKey, storageOptions.SecretKey, s3Config);
using var api = new HttpClient { BaseAddress = new Uri(apiBase), Timeout = TimeSpan.FromMinutes(5) };
using var transfer = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };

var jsonOptions = new JsonSerializerOptions
{
    PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
};
var suffix = DateTime.UtcNow.ToString("yyyyMMddHHmmss") + Guid.NewGuid().ToString("N")[..8];
var userNames = new List<string>();
var roomSlugs = new List<string>();
var uploads = new List<(long Id, string Token)>();
var testUsers = new List<(long Id, string Username, string Token)>();
var messages = new List<(long Id, string Token)>();
var passed = new List<string>();
var currentStep = "starting";
var failed = false;
var cleanupFailed = false;

try
{
    currentStep = "API readiness";
    var swagger = await transfer.GetAsync($"{apiBase}/swagger/v1/swagger.json");
    Require(swagger.StatusCode == HttpStatusCode.OK, $"API readiness returned HTTP {(int)swagger.StatusCode}");
    Pass("API reachable on port 5086");

    currentStep = "registering temporary test users";
    var owner = await CreateUserAsync("owner");
    var second = await CreateUserAsync("second");
    testUsers.Add(owner);
    testUsers.Add(second);
    Pass("two temporary API users registered");

    currentStep = "creating test rooms";
    var publicRoom = await CreateRoomAsync(owner.Token, $"r2-smoke-public-{suffix}", "public");
    roomSlugs.Add(publicRoom.Slug);
    var privateRoom = await CreateRoomAsync(owner.Token, $"r2-smoke-private-{suffix}", "private");
    roomSlugs.Add(privateRoom.Slug);
    var joinPublic = await ApiJsonAsync(
        HttpMethod.Post, $"/api/chat/rooms/{publicRoom.Slug}/join", second.Token);
    RequireStatus(joinPublic, HttpStatusCode.OK, "joining second user to public room");
    Pass("public and private test rooms created");

    var png = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR4nGP4z8DwHwAFAAH/iZk9HQAAAABJRU5ErkJggg==");
    var pngHash = Hash(png);
    currentStep = "PNG upload";
    var pngUpload = await UploadSingleAsync(owner.Token, publicRoom.Id, "r2-smoke.png", "image/png", png, pngHash);
    var pngMessage = await SendMessageAsync(owner.Token, publicRoom.Slug, pngUpload.UploadId, "r2-smoke.png");
    messages.Add((pngMessage.MessageId, owner.Token));
    Pass("PNG uploaded and attached to a message");

    var pdf = Encoding.ASCII.GetBytes(
        "%PDF-1.4\n1 0 obj << /Type /Catalog >> endobj\ntrailer << /Root 1 0 R >>\n%%EOF\n");
    currentStep = "PDF upload with space before extension";
    var pdfUpload = await UploadSingleAsync(
        owner.Token, privateRoom.Id, "r2 smoke .pdf", "application/pdf", pdf, Hash(pdf));
    var pdfMessage = await SendMessageAsync(owner.Token, privateRoom.Slug, pdfUpload.UploadId, "r2 smoke .pdf");
    messages.Add((pdfMessage.MessageId, owner.Token));
    Pass("PDF named with a space before .pdf uploaded and attached");

    var largeFile = new byte[20 * 1024 * 1024];
    var largeHash = Hash(largeFile);
    currentStep = "20 MB multipart upload";
    var largeInit = await ApiJsonAsync(HttpMethod.Post, "/api/files/init", owner.Token, new
    {
        name = "r2-resume-smoke.bin",
        size = largeFile.LongLength,
        mime = "application/octet-stream",
        room_id = publicRoom.Id,
        sha256 = largeHash,
    });
    RequireStatus(largeInit, HttpStatusCode.OK, currentStep);
    var largeUploadId = largeInit.Body!.Value.GetProperty("upload_id").GetInt64();
    uploads.Add((largeUploadId, owner.Token));
    var partSize = largeInit.Body.Value.GetProperty("part_size").GetInt32();
    var initialParts = largeInit.Body.Value.GetProperty("parts").EnumerateArray().ToArray();
    Require(initialParts.Length == 3, "20 MB file did not produce three multipart parts");
    var partEtags = new Dictionary<int, string>();
    var firstUrl = initialParts.Single(p => p.GetProperty("part_number").GetInt32() == 1)
        .GetProperty("url").GetString()!;
    partEtags[1] = await PutPartAsync(firstUrl, largeFile, 0, partSize);

    currentStep = "resuming multipart upload after client interruption";
    var resume = await ApiJsonAsync(HttpMethod.Post, $"/api/files/{largeUploadId}/resume", owner.Token, new { });
    RequireStatus(resume, HttpStatusCode.OK, currentStep);
    var resumeBody = resume.Body!.Value;
    var uploadedParts = resumeBody.GetProperty("uploaded_parts").EnumerateArray().ToArray();
    var missingParts = resumeBody.GetProperty("missing_parts").EnumerateArray().ToArray();
    Require(uploadedParts.Length == 1 && uploadedParts[0].GetProperty("part_number").GetInt32() == 1,
        "resume did not recognize the already-uploaded part");
    Require(missingParts.Length == 2, "resume did not return the two missing part URLs");
    foreach (var missing in missingParts)
    {
        var number = missing.GetProperty("part_number").GetInt32();
        var offset = (number - 1) * partSize;
        var count = Math.Min(partSize, largeFile.Length - offset);
        partEtags[number] = await PutPartAsync(
            missing.GetProperty("url").GetString()!, largeFile, offset, count);
    }

    var complete = await ApiJsonAsync(
        HttpMethod.Post,
        $"/api/files/{largeUploadId}/complete",
        owner.Token,
        new
        {
            parts = partEtags.OrderBy(p => p.Key)
                .Select(p => new { part_number = p.Key, etag = p.Value })
                .ToArray(),
        });
    RequireStatus(complete, HttpStatusCode.OK, currentStep);
    var largeMessage = await SendMessageAsync(
        owner.Token, publicRoom.Slug, largeUploadId, "r2-resume-smoke.bin");
    messages.Add((largeMessage.MessageId, owner.Token));
    Pass("20 MB multipart upload completed after API resume");

    currentStep = "non-member access rejection";
    var denied = await ApiJsonAsync(
        HttpMethod.Get, $"/api/files/{pdfMessage.AttachmentId}/download", second.Token);
    RequireStatus(denied, HttpStatusCode.NotFound, currentStep);
    Pass("private-room non-member download was rejected with 404");

    currentStep = "waiting for hash verification and thumbnail generation";
    await Task.Delay(TimeSpan.FromSeconds(95));
    currentStep = "member download";
    await DownloadAndCheckAsync(owner.Token, pngMessage.AttachmentId, png.Length);
    Pass("room member downloaded the PNG");

    currentStep = "thumbnail generation";
    var thumbnail = await ApiJsonAsync(
        HttpMethod.Get, $"/api/files/{pngMessage.AttachmentId}/thumbnail", owner.Token);
    RequireStatus(thumbnail, HttpStatusCode.OK, currentStep);
    var thumbnailUrl = thumbnail.Body!.Value.GetProperty("url").GetString()!;
    using (var thumbnailResponse = await transfer.GetAsync(thumbnailUrl))
    {
        Require(thumbnailResponse.IsSuccessStatusCode,
            $"thumbnail download returned HTTP {(int)thumbnailResponse.StatusCode}");
        var mediaType = thumbnailResponse.Content.Headers.ContentType?.MediaType ?? "missing";
        var thumbnailBytes = await thumbnailResponse.Content.ReadAsByteArrayAsync();
        Require(thumbnailBytes.Length > 0, "thumbnail response was empty");
        var isWebp = thumbnailBytes.Length >= 12 &&
            Encoding.ASCII.GetString(thumbnailBytes, 0, 4) == "RIFF" &&
            Encoding.ASCII.GetString(thumbnailBytes, 8, 4) == "WEBP";
        Console.WriteLine($"THUMBNAIL: media type {mediaType}; WebP signature {isWebp}");
        Require(isWebp, "thumbnail endpoint returned the original image instead of a generated WebP");
        Require(string.Equals(mediaType, "image/webp", StringComparison.OrdinalIgnoreCase),
            "generated thumbnail response did not use image/webp");
    }
    Pass("generated PNG thumbnail downloaded as image/webp");

    currentStep = "second-user dedup hit";
    var dedupInit = await ApiJsonAsync(HttpMethod.Post, "/api/files/init", second.Token, new
    {
        name = "r2-resume-smoke-copy.bin",
        size = largeFile.LongLength,
        mime = "application/octet-stream",
        room_id = publicRoom.Id,
        sha256 = largeHash,
    });
    RequireStatus(dedupInit, HttpStatusCode.OK, currentStep);
    var dedupBody = dedupInit.Body!.Value;
    if (!dedupBody.GetProperty("dedup").GetBoolean())
    {
        var unexpectedUploadId = dedupBody.GetProperty("upload_id").GetInt64();
        uploads.Add((unexpectedUploadId, second.Token));
        throw new SmokeFailure("second user did not receive a dedup hit");
    }

    var proofs = new List<object>();
    foreach (var range in dedupBody.GetProperty("ranges").EnumerateArray())
    {
        var offset = range.GetProperty("offset").GetInt64();
        var length = range.GetProperty("length").GetInt32();
        proofs.Add(new
        {
            offset,
            length,
            sha256 = HashSpan(largeFile.AsSpan(checked((int)offset), length)),
        });
    }
    var dedupUploadId = dedupBody.GetProperty("upload_id").GetInt64();
    uploads.Add((dedupUploadId, second.Token));
    var possession = await ApiJsonAsync(
        HttpMethod.Post,
        $"/api/files/{dedupUploadId}/possession",
        second.Token,
        new { proofs });
    RequireStatus(possession, HttpStatusCode.OK, currentStep);
    var dedupMessage = await SendMessageAsync(
        second.Token, publicRoom.Slug, dedupUploadId, "r2-resume-smoke-copy.bin");
    messages.Add((dedupMessage.MessageId, second.Token));
    Pass("second user deduplicated the 20 MB file and proved possession");

    currentStep = "deleting test messages through the API";
    foreach (var message in messages.ToArray())
    {
        var deletion = await ApiJsonAsync(
            HttpMethod.Delete, $"/api/chat/messages/{message.Id}", message.Token);
        RequireStatus(deletion, HttpStatusCode.OK, currentStep);
    }
    messages.Clear();
    Pass("all test messages deleted through the API");
}
catch (Exception ex)
{
    failed = true;
    Console.WriteLine(ex is SmokeFailure
        ? $"FAIL: {currentStep}: {ex.Message}"
        : $"FAIL: {currentStep} ({ex.GetType().Name})");
}
finally
{
    try
    {
        await CleanupAsync();
    }
    catch (Exception ex)
    {
        cleanupFailed = true;
        Console.WriteLine($"CLEANUP FAILED ({ex.GetType().Name}); scoped test data may remain");
    }
}

foreach (var item in passed)
    Console.WriteLine($"PASS: {item}");

Environment.ExitCode = failed || cleanupFailed ? 1 : 0;

async Task<(long Id, string Username, string Token)> CreateUserAsync(string label)
{
    var username = $"r2smoke{suffix}{label}";
    userNames.Add(username);
    var password = Guid.NewGuid().ToString("N") + "A1!";
    var email = $"{username}@example.invalid";
    var registration = await ApiJsonAsync(HttpMethod.Post, "/api/auth/register/", null, new
    {
        username,
        email,
        password,
        password2 = password,
    });
    RequireStatus(registration, HttpStatusCode.Created, "registering temporary test user");
    var id = registration.Body!.Value.GetProperty("id").GetInt64();
    var login = await ApiJsonAsync(HttpMethod.Post, "/api/auth/login/", null, new { username, password });
    RequireStatus(login, HttpStatusCode.OK, "logging in temporary test user");
    var token = login.Body!.Value.GetProperty("access").GetString()!;
    return (id, username, token);
}

async Task<(long Id, string Slug)> CreateRoomAsync(string token, string name, string type)
{
    var response = await ApiJsonAsync(HttpMethod.Post, "/api/chat/rooms/", token, new { name, type });
    RequireStatus(response, HttpStatusCode.Created, "creating test room");
    return (
        response.Body!.Value.GetProperty("id").GetInt64(),
        response.Body.Value.GetProperty("slug").GetString()!);
}

async Task<(long UploadId, long FileId)> UploadSingleAsync(
    string token, long roomId, string name, string mime, byte[] bytes, string sha256)
{
    var init = await ApiJsonAsync(HttpMethod.Post, "/api/files/init", token, new
    {
        name,
        size = bytes.LongLength,
        mime,
        room_id = roomId,
        sha256,
    });
    RequireStatus(init, HttpStatusCode.OK, $"initializing {name}");
    var body = init.Body!.Value;
    var uploadId = body.GetProperty("upload_id").GetInt64();
    uploads.Add((uploadId, token));
    var part = body.GetProperty("parts")[0];
    var etag = await PutPartAsync(part.GetProperty("url").GetString()!, bytes, 0, bytes.Length);
    var complete = await ApiJsonAsync(HttpMethod.Post, $"/api/files/{uploadId}/complete", token, new
    {
        parts = new[] { new { part_number = 1, etag } },
    });
    RequireStatus(complete, HttpStatusCode.OK, $"completing {name}");
    return (uploadId, complete.Body!.Value.GetProperty("file_id").GetInt64());
}

async Task<string> PutPartAsync(string url, byte[] bytes, int offset, int count)
{
    using var request = new HttpRequestMessage(HttpMethod.Put, url);
    request.Content = new ByteArrayContent(bytes, offset, count);
    using var response = await transfer.SendAsync(request);
    Require(response.IsSuccessStatusCode, $"presigned part upload returned HTTP {(int)response.StatusCode}");
    if (response.Headers.ETag is { } entityTag)
        return entityTag.ToString();
    if (response.Headers.TryGetValues("ETag", out var values))
        return values.First();
    throw new SmokeFailure("presigned part response did not contain an ETag");
}

async Task<(long MessageId, long AttachmentId)> SendMessageAsync(
    string token, string slug, long uploadId, string name)
{
    var ticketResponse = await ApiJsonAsync(HttpMethod.Post, "/api/ws/ticket", token, new
    {
        kind = "chat",
        room_slug = slug,
    });
    RequireStatus(ticketResponse, HttpStatusCode.OK, "requesting a WebSocket ticket");
    var ticket = ticketResponse.Body!.Value.GetProperty("ticket").GetString()!;

    using var socket = new ClientWebSocket();
    var uri = new Uri($"ws://localhost:5086/ws/chat/{slug}/?ticket={Uri.EscapeDataString(ticket)}");
    await socket.ConnectAsync(uri, CancellationToken.None);
    var frame = JsonSerializer.Serialize(new
    {
        type = "message",
        message = $"R2 smoke test {suffix}",
        attachments = new[] { new { upload_id = uploadId, name } },
    }, jsonOptions);
    var requestBytes = Encoding.UTF8.GetBytes(frame);
    await socket.SendAsync(
        new ArraySegment<byte>(requestBytes),
        WebSocketMessageType.Text,
        true,
        CancellationToken.None);

    while (true)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[8192];
        WebSocketReceiveResult result;
        do
        {
            result = await socket.ReceiveAsync(new ArraySegment<byte>(chunk), CancellationToken.None);
            if (result.MessageType == WebSocketMessageType.Close)
                throw new SmokeFailure("WebSocket closed before the message acknowledgement");
            buffer.Write(chunk, 0, result.Count);
        } while (!result.EndOfMessage);

        using var doc = JsonDocument.Parse(buffer.ToArray());
        var root = doc.RootElement;
        var type = root.TryGetProperty("type", out var typeElement) ? typeElement.GetString() : null;
        if (type == "message_error")
            throw new SmokeFailure("WebSocket rejected the test attachment");
        if (type != "message")
            continue;
        var attachments = root.GetProperty("attachments");
        Require(attachments.GetArrayLength() == 1, "message acknowledgement omitted the attachment");
        var messageResult = (
            root.GetProperty("message_id").GetInt64(),
            attachments[0].GetProperty("id").GetInt64());
        return messageResult;
    }
}

async Task DownloadAndCheckAsync(string token, long attachmentId, int expectedLength)
{
    var response = await ApiJsonAsync(HttpMethod.Get, $"/api/files/{attachmentId}/download", token);
    RequireStatus(response, HttpStatusCode.OK, "requesting member download");
    var url = response.Body!.Value.GetProperty("url").GetString()!;
    using var download = await transfer.GetAsync(url);
    Require(download.IsSuccessStatusCode, $"member download returned HTTP {(int)download.StatusCode}");
    var data = await download.Content.ReadAsByteArrayAsync();
    Require(data.Length == expectedLength, "member download length did not match the uploaded file");
}

async Task<ApiResponse> ApiJsonAsync(HttpMethod method, string path, string? token, object? body = null)
{
    using var request = new HttpRequestMessage(method, path);
    if (!string.IsNullOrWhiteSpace(token))
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
    if (body is not null)
        request.Content = new StringContent(
            JsonSerializer.Serialize(body, jsonOptions),
            Encoding.UTF8,
            "application/json");
    using var response = await api.SendAsync(request);
    var text = await response.Content.ReadAsStringAsync();
    JsonElement? parsed = null;
    if (!string.IsNullOrWhiteSpace(text))
    {
        using var document = JsonDocument.Parse(text);
        parsed = document.RootElement.Clone();
    }
    return new ApiResponse(response.StatusCode, parsed);
}

async Task CleanupAsync()
{
    if (userNames.Count == 0)
        return;

    var dbOptions = new DbContextOptionsBuilder<AppDbContext>()
        .UseNpgsql(connectionString)
        .Options;
    await using var db = new AppDbContext(dbOptions);
    var discoveredUsers = await db.Users
        .Where(user => user.Username.StartsWith("r2smoke"))
        .ToListAsync();
    var previousSmokeUsers = discoveredUsers
        .Where(user => Regex.IsMatch(
            user.Username,
            @"^r2smoke\d{14}[a-f0-9]{8}(owner|second)$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
        .Select(user => user.Id)
        .ToArray();
    var testUserIds = await db.Users
        .Where(user => userNames.Contains(user.Username))
        .Select(user => user.Id)
        .ToListAsync();
    testUserIds.AddRange(previousSmokeUsers);
    testUserIds = testUserIds.Distinct().ToList();
    var discoveredRooms = await db.Rooms
        .Where(room => room.Slug.StartsWith("r2-smoke-public-") ||
            room.Slug.StartsWith("r2-smoke-private-"))
        .ToListAsync();
    var previousSmokeRoomIds = discoveredRooms
        .Where(room => Regex.IsMatch(
            room.Slug,
            @"^r2-smoke-(public|private)-\d{14}[a-f0-9]{8}$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
        .Select(room => room.Id)
        .ToArray();
    var testRoomIds = await db.Rooms
        .Where(room => roomSlugs.Contains(room.Slug))
        .Select(room => room.Id)
        .ToListAsync();
    testRoomIds.AddRange(previousSmokeRoomIds);
    testRoomIds = testRoomIds.Distinct().ToList();

    var testMessages = await db.Messages
        .Where(message => testRoomIds.Contains(message.RoomId) && testUserIds.Contains(message.SenderId))
        .Select(message => new { message.Id, message.SenderId })
        .ToListAsync();
    var tokenByUserId = testUsers.ToDictionary(user => user.Id, user => user.Token);
    foreach (var message in testMessages)
    {
        if (!tokenByUserId.TryGetValue(message.SenderId, out var token))
            continue;
        try
        {
            var response = await ApiJsonAsync(HttpMethod.Delete, $"/api/chat/messages/{message.Id}", token);
            if (response.Status != HttpStatusCode.OK)
                Console.WriteLine($"CLEANUP: message deletion returned HTTP {(int)response.Status}");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"CLEANUP: API message deletion failed ({ex.GetType().Name}); removing scoped records directly");
        }
    }

    var uploadsForCleanup = await db.FileUploads
        .Where(upload => testUserIds.Contains(upload.UserId) || testRoomIds.Contains(upload.RoomId))
        .ToListAsync();
    var messageIds = testMessages.Select(message => message.Id).ToArray();
    var attachmentRows = await db.MessageAttachments
        .Where(attachment => messageIds.Contains(attachment.MessageId))
        .ToListAsync();
    var fileIds = uploadsForCleanup
        .Where(upload => upload.FileId.HasValue)
        .Select(upload => upload.FileId!.Value)
        .Concat(attachmentRows.Select(attachment => attachment.FileId))
        .Concat(attachmentRows.Where(attachment => attachment.ThumbnailFileId.HasValue)
            .Select(attachment => attachment.ThumbnailFileId!.Value))
        .Distinct()
        .ToArray();
    var storedFiles = await db.StoredFiles
        .Where(file => fileIds.Contains(file.Id))
        .ToListAsync();

    foreach (var upload in uploadsForCleanup.Where(upload => !string.IsNullOrWhiteSpace(upload.StorageUploadId)))
    {
        try
        {
            await storage.AbortAsync(upload.StorageKey, upload.StorageUploadId!, CancellationToken.None);
        }
        catch (AmazonServiceException exception) when (exception.ErrorCode is "NoSuchUpload" or "NoSuchKey")
        {
        }
        catch (AmazonS3Exception exception)
        {
            cleanupFailed = true;
            ReportS3CleanupError(exception, "abort multipart upload");
        }
    }

    foreach (var key in storedFiles.Select(file => file.StorageKey)
        .Concat(uploadsForCleanup.Select(upload => upload.StorageKey))
        .Distinct(StringComparer.Ordinal))
    {
        try
        {
            await storage.DeleteAsync(key, CancellationToken.None);
        }
        catch (AmazonS3Exception exception) when (exception.ErrorCode is "NoSuchKey" or "NoSuchBucket")
        {
        }
        catch (AmazonS3Exception exception)
        {
            cleanupFailed = true;
            ReportS3CleanupError(exception, "delete stored test object");
        }
    }

    try
    {
        var objectCount = await DeleteObjectsUnderPrefixAsync();
        Console.WriteLine($"CLEANUP: removed {objectCount} R2 objects and multipart sessions under the test prefix");
    }
    catch (AmazonS3Exception exception)
    {
        cleanupFailed = true;
        ReportS3CleanupError(exception, "list/delete test objects or multipart uploads");
    }
    catch (AmazonServiceException exception)
    {
        cleanupFailed = true;
        Console.WriteLine($"CLEANUP: R2 operation failed ({exception.GetType().Name})");
    }

    var relatedNotifications = await db.Notifications
        .Where(notification =>
            testUserIds.Contains(notification.SenderId) ||
            testUserIds.Contains(notification.RecipientId) ||
            (notification.RoomId.HasValue && testRoomIds.Contains(notification.RoomId.Value)))
        .ToListAsync();
    var reactions = await db.MessageReactions
        .Where(reaction => messageIds.Contains(reaction.MessageId) || testUserIds.Contains(reaction.UserId))
        .ToListAsync();
    var messagesToRemove = await db.Messages
        .Where(message => testRoomIds.Contains(message.RoomId) && testUserIds.Contains(message.SenderId))
        .ToListAsync();
    var roomsToRemove = await db.Rooms
        .Include(room => room.RoomMembers)
        .Where(room => testRoomIds.Contains(room.Id))
        .ToListAsync();
    var usersToRemove = await db.Users
        .Where(user => testUserIds.Contains(user.Id))
        .ToListAsync();

    db.MessageAttachments.RemoveRange(attachmentRows);
    db.MessageReactions.RemoveRange(reactions);
    db.Messages.RemoveRange(messagesToRemove);
    db.Notifications.RemoveRange(relatedNotifications);
    db.FileUploads.RemoveRange(uploadsForCleanup);
    db.StoredFiles.RemoveRange(storedFiles);
    db.Rooms.RemoveRange(roomsToRemove);
    db.Users.RemoveRange(usersToRemove);
    await db.SaveChangesAsync();
    Console.WriteLine("CLEANUP: removed temporary users, rooms, uploads, files, and messages");
}

async Task<int> DeleteObjectsUnderPrefixAsync()
{
    var deleted = 0;
    string? continuationToken = null;
    do
    {
        var response = await s3.ListObjectsV2Async(new ListObjectsV2Request
        {
            BucketName = bucketExpected,
            Prefix = prefix,
            ContinuationToken = continuationToken,
        });
        foreach (var item in response.S3Objects)
        {
            if (!item.Key.StartsWith(prefix, StringComparison.Ordinal))
                continue;
            await s3.DeleteObjectAsync(new DeleteObjectRequest
            {
                BucketName = bucketExpected,
                Key = item.Key,
            });
            deleted++;
        }
        continuationToken = response.IsTruncated ? response.NextContinuationToken : null;
    } while (continuationToken is not null);

    string? keyMarker = null;
    string? uploadIdMarker = null;
    do
    {
        var response = await s3.ListMultipartUploadsAsync(new ListMultipartUploadsRequest
        {
            BucketName = bucketExpected,
            Prefix = prefix,
            KeyMarker = keyMarker,
            UploadIdMarker = uploadIdMarker,
        });
        foreach (var upload in response.MultipartUploads)
        {
            if (!upload.Key.StartsWith(prefix, StringComparison.Ordinal))
                continue;
            await s3.AbortMultipartUploadAsync(new AbortMultipartUploadRequest
            {
                BucketName = bucketExpected,
                Key = upload.Key,
                UploadId = upload.UploadId,
            });
        }
        keyMarker = response.IsTruncated ? response.NextKeyMarker : null;
        uploadIdMarker = response.IsTruncated ? response.NextUploadIdMarker : null;
    } while (keyMarker is not null);

    return deleted;
}

void RequireStatus(ApiResponse response, HttpStatusCode expected, string step)
    => Require(response.Status == expected, $"{step} returned HTTP {(int)response.Status}");

void Require(bool condition, string message)
{
    if (!condition)
        throw new SmokeFailure(message);
}

void Pass(string message) => passed.Add(message);

void ReportS3CleanupError(AmazonS3Exception exception, string operation)
{
    var code = string.IsNullOrWhiteSpace(exception.ErrorCode) ? "unknown" : exception.ErrorCode;
    var requestId = string.IsNullOrWhiteSpace(exception.RequestId) ? "unavailable" : exception.RequestId;
    Console.WriteLine(
        $"CLEANUP: {operation} failed for bucket {bucketExpected}, code {code}, HTTP {(int)exception.StatusCode}, request id {requestId}");
}

static string Hash(byte[] bytes) => HashSpan(bytes.AsSpan());

static string HashSpan(ReadOnlySpan<byte> bytes)
    => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

sealed record ApiResponse(HttpStatusCode Status, JsonElement? Body);

sealed class SmokeFailure(string message) : Exception(message);
