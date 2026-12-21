using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using ChatRoom.Api.Data;
using ChatRoom.Api.Data.Entities;
using ChatRoom.Api.Files;
using ChatRoom.Api.Services;
using ChatRoom.Api.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ChatRoom.Api.Realtime;

// One attachment the client wants to attach to a message (by upload id).
// Meta is the raw JSON voice metadata (Phase 4), validated in SaveMessageAsync.
public sealed record IncomingAttachment(long UploadId, string Name, string? Meta = null);

public interface IRealtimeService
{
    Task SetOnlineAsync(User user, bool online, CancellationToken ct);
    Task<string?> SaveMessageAsync(
        User user,
        Room room,
        string content,
        IReadOnlyList<IncomingAttachment> attachments,
        CancellationToken ct,
        string? clientMessageId = null,
        long? replyToId = null);
    Task<string?> ToggleReactionAsync(User user, Room room, long messageId, string emoji, CancellationToken ct);
    Task BroadcastMessageDeletedAsync(Room room, long messageId, CancellationToken ct);
    Task BroadcastAttachmentRemovedAsync(Room room, long attachmentId, CancellationToken ct);
    // Phase 2: typing indicators + presence.
    Task HandleTypingAsync(User user, Room room, string state, CancellationToken ct);
    Task BroadcastPresenceAsync(User subject, bool online, CancellationToken ct);
    void SchedulePresenceOfflineAsync(User subject);
    Task<List<Dtos.PresenceDto>> GetPresenceAsync(long viewerId, IReadOnlyList<string> usernames, CancellationToken ct);
}

// Business logic for the WebSocket consumer (Django's ChatConsumer helpers).
// Returns the JSON frame to broadcast to the room group (null = nothing to send).
public class RealtimeService : IRealtimeService
{
    private readonly AppDbContext _db;
    private readonly IRoomAccessService _access;
    private readonly IRoomConnectionManager _manager;
    private readonly IUserConnectionManager _userConnections;
    private readonly IRobotService _robot;
    private readonly IFileStorage _storage;
    private readonly ILogger<RealtimeService> _logger;
    private readonly int _maxFilesPerMessage;
    private readonly MessagesOptions _messagesOptions;
    private readonly ReactionsOptions _reactionsOptions;
    private readonly MessageSendRateLimiter _sendRateLimiter;
    private readonly IServiceScopeFactory? _scopeFactory;

    private static readonly Regex ClientMsgIdPattern = new("^[A-Za-z0-9_-]{1,64}$", RegexOptions.Compiled);
    private static readonly ConcurrentDictionary<string, DateTime> TypingLastStart = new();
    private static readonly ConcurrentDictionary<long, CancellationTokenSource> PresenceOfflineTimers = new();

    // snake_case + the same timestamp format Django used (str(datetime) -> "YYYY-MM-DD HH:MM:SS+00:00").
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        Converters = { new UtcDateTimeJsonConverter() },
    };

    public RealtimeService(
        AppDbContext db,
        IRoomAccessService access,
        IRoomConnectionManager manager,
        IUserConnectionManager userConnections,
        IOptions<StorageOptions> storage,
        IFileStorage fileStorage,
        ILogger<RealtimeService> logger,
        IRobotService robot,
        IOptions<MessagesOptions>? messagesOptions = null,
        IOptions<ReactionsOptions>? reactionsOptions = null,
        MessageSendRateLimiter? sendRateLimiter = null,
        IServiceScopeFactory? scopeFactory = null)
    {
        _db = db;
        _access = access;
        _manager = manager;
        _userConnections = userConnections;
        _robot = robot;
        _storage = fileStorage;
        _logger = logger;
        _maxFilesPerMessage = storage.Value.Limits.MaxFilesPerMessage;
        _messagesOptions = messagesOptions?.Value ?? new MessagesOptions();
        _reactionsOptions = reactionsOptions?.Value ?? new ReactionsOptions();
        _sendRateLimiter = sendRateLimiter ?? new MessageSendRateLimiter(_messagesOptions);
        _scopeFactory = scopeFactory;
    }

    public async Task SetOnlineAsync(User user, bool online, CancellationToken ct)
    {
        var profile = await _db.UserProfiles.FirstOrDefaultAsync(p => p.UserId == user.Id, ct);
        if (profile is null) return;          // Django swallowed errors here too
        if (string.Equals(user.Username, "robot", StringComparison.OrdinalIgnoreCase))
        {
            if (profile.IsOnline)
            {
                profile.IsOnline = false;
                await _db.SaveChangesAsync(ct);
            }
            return;
        }
        profile.IsOnline = online;
        profile.LastSeen = DateTime.UtcNow;   // auto_now
        await _db.SaveChangesAsync(ct);
    }

    public async Task<string?> SaveMessageAsync(
        User user,
        Room room,
        string content,
        IReadOnlyList<IncomingAttachment> attachments,
        CancellationToken ct,
        string? clientMessageId = null,
        long? replyToId = null)
    {
        // Defense in depth: even if a socket is open, a non-member cannot post.
        if (!await _access.CanAccessAsync(user.Id, room.Id, ct)) return null;

        // Phase 3B: in a direct room, a blocked pair cannot exchange messages.
        // The sender gets cannot_send; the blocked user receives nothing and the
        // room itself stays in place.
        if (room.RoomType == RoomTypes.Direct)
        {
            var otherId = await _db.RoomMembers.AsNoTracking()
                .Where(m => m.RoomId == room.Id && m.UserId != user.Id)
                .Select(m => (long?)m.UserId).FirstOrDefaultAsync(ct);
            if (otherId is not null && await BlocksService.IsBlockedEitherWayAsync(_db, user.Id, otherId.Value, ct))
                return SerializeMessageError("cannot_send", clientMessageId);
        }

        // Phase 2: idempotent sends. client_msg_id (max 64, [A-Za-z0-9_-]) is stored
        // and unique per (room, sender); a retry returns the original frame flagged
        // "deduped":true (the middleware then sends it only to the sender socket).
        if (!string.IsNullOrEmpty(clientMessageId) && !ClientMsgIdPattern.IsMatch(clientMessageId))
            return SerializeMessageError("invalid_client_msg_id", clientMessageId);

        if (!string.IsNullOrEmpty(clientMessageId))
        {
            var existing = await LoadByClientMsgIdAsync(room.Id, user.Id, clientMessageId, ct);
            if (existing is not null)
                return await BuildDedupedFrameAsync(existing, user.Username, clientMessageId, ct);
        }

        // Phase 1 item 6: length cap (Messages:MaxLength, default 4000), counted in
        // text elements (graphemes) so emoji never count double. The socket
        // stays open; only this send is rejected with a message_error frame.
        if (new StringInfo(content).LengthInTextElements > _messagesOptions.MaxLength)
            return SerializeMessageError("too_long", clientMessageId);

        if (attachments.Count > _maxFilesPerMessage)
            return SerializeMessageError("too_many_attachments", clientMessageId);

        // Resolve + validate attachments. A file may be referenced only after its upload
        // completed and the magic-number check passed (condition 1): completed upload, owned
        // by the sender, destined for THIS room. Any invalid attachment rejects the message.
        var resolved = new List<(StoredFile File, string OriginalName, string? Meta, string Kind)>();
        foreach (var a in attachments)
        {
            var up = await _db.FileUploads.FirstOrDefaultAsync(u =>
                u.Id == a.UploadId && u.UserId == user.Id &&
                u.Status == FileUploadStatus.Completed && u.RoomId == room.Id && u.FileId != null, ct);
            if (up is null)
                return SerializeMessageError("attachment_unavailable", clientMessageId);

            var file = await _db.StoredFiles.FirstOrDefaultAsync(f => f.Id == up.FileId, ct);
            if (file is null || file.Status == StoredFileStatus.Rejected)
                return SerializeMessageError("attachment_unavailable", clientMessageId);

            // Phase 4: voice metadata is validated against the detected mime
            // (audio allowlist) + duration/waveform bounds; stored normalized.
            // A valid meta marks the attachment kind "voice"; audio without
            // meta stays "file" (pre-Phase-4 behavior preserved).
            if (!Files.VoiceMeta.TryNormalize(a.Meta, file.DetectedMime, out var normalizedMeta))
                return SerializeMessageError("invalid_attachment_meta", clientMessageId);
            var kind = file.DetectedMime.StartsWith("image/", StringComparison.OrdinalIgnoreCase)
                ? AttachmentKind.Image
                : normalizedMeta is not null ? AttachmentKind.Voice : AttachmentKind.File;

            resolved.Add((file, up.OriginalName, normalizedMeta, kind));
        }

        // Phase 1 item 6: per-user send rate limit (20/10s + 120/min). Rejected sends
        // get a message_error with retry_after_seconds; the socket stays open.
        if (!_sendRateLimiter.TryAcquire(user.Id, DateTime.UtcNow, out var retryAfterSeconds))
            return SerializeMessageError("rate_limited", clientMessageId, retryAfterSeconds);

        await using var tx = await _db.Database.BeginTransactionAsync(ct);

        // Validate the quoted parent belongs to the same room; otherwise ignore the reply.
        if (replyToId is { } rid && rid > 0)
        {
            var parentRoom = await _db.Messages.AsNoTracking()
                .Where(m => m.Id == rid)
                .Select(m => (long?)m.RoomId)
                .FirstOrDefaultAsync(ct);
            if (parentRoom != room.Id) replyToId = null;
        }

        var message = new Message
        {
            RoomId = room.Id,
            SenderId = user.Id,
            Content = content,
            ClientMsgId = string.IsNullOrEmpty(clientMessageId) ? null : clientMessageId,
            ReplyToId = replyToId,
            Timestamp = DateTime.UtcNow,
        };
        _db.Messages.Add(message);
        try
        {
            await _db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException) when (!string.IsNullOrEmpty(clientMessageId))
        {
            // Lost a race with the same client_msg_id: roll back and return the winner.
            await tx.RollbackAsync(ct);
            _db.ChangeTracker.Clear();
            var winner = await LoadByClientMsgIdAsync(room.Id, user.Id, clientMessageId, ct);
            if (winner is null) throw;
            return await BuildDedupedFrameAsync(winner, user.Username, clientMessageId, ct);
        }

        // Create attachments + bump ref_count (atomic UPDATE) in the same transaction.
        var attachmentDtos = new List<Dtos.AttachmentDto>();
        foreach (var (file, originalName, meta, kind) in resolved)
        {
            var att = new MessageAttachment
            {
                MessageId = message.Id,
                FileId = file.Id,
                OriginalName = originalName,
                Kind = kind,
                Meta = meta,
            };
            _db.MessageAttachments.Add(att);
            await _db.SaveChangesAsync(ct); // get att.Id for the frame

            await _db.Database.ExecuteSqlRawAsync(
                "UPDATE stored_files SET ref_count = ref_count + 1, zero_since = NULL WHERE id = {0}",
                new object[] { file.Id }, ct);

            attachmentDtos.Add(new Dtos.AttachmentDto
            {
                Id = att.Id,
                Name = originalName,
                Size = file.Size,
                Mime = file.DetectedMime,
                Kind = kind,
                Meta = Files.VoiceMeta.Parse(meta),
            });
        }

        // Phase 3C notification fan-out (inside the send transaction):
        // - coalesce unread "message" notifications to <=1 per (recipient, room)
        //   with payload.count;
        // - @mentions (max 10, room members only) always notify as "mention";
        // - muted rooms suppress message/reaction (mentions still notify);
        // - notify_mentions_only suppresses plain messages;
        // - blocked pairs get nothing (Phase 3B).
        var blockedWithSender = await BlocksService.BlockedWithAsync(_db, user.Id, ct);
        var memberRows = await _db.RoomMembers.AsNoTracking()
            .Where(m => m.RoomId == room.Id && m.UserId != user.Id)
            .Select(m => new { m.UserId, m.MutedUntil, Username = m.User.Username })
            .ToListAsync(ct);
        memberRows = memberRows.Where(m => !blockedWithSender.Contains(m.UserId)).ToList();

        if (memberRows.Count > 0)
        {
            var memberIds = memberRows.Select(m => m.UserId).ToList();
            var mentionsOnlyIds = (await _db.UserSettings.AsNoTracking()
                .Where(s => memberIds.Contains(s.UserId) && s.NotifyMentionsOnly)
                .Select(s => s.UserId).ToListAsync(ct)).ToHashSet();
            var mentionedIds = ParseMentions(content, memberRows.Select(m => (m.UserId, m.Username)));
            var preview = $"{user.Username}: {Truncate(content, 80)}";
            var nowN = DateTime.UtcNow;

            foreach (var member in memberRows)
            {
                var muted = member.MutedUntil is { } mu && mu > nowN;
                var isMentioned = mentionedIds.Contains(member.UserId);

                if (isMentioned)
                {
                    _db.Notifications.Add(NotificationFactory.Create(
                        member.UserId, user.Id, Notification.TypeMention, preview, room.Id,
                        new { room_slug = room.Slug, message_id = message.Id, sender_username = user.Username }));
                }

                if (mentionsOnlyIds.Contains(member.UserId) || muted) continue;

                var existing = await _db.Notifications.FirstOrDefaultAsync(n =>
                    n.RecipientId == member.UserId && n.RoomId == room.Id
                    && n.Type == Notification.TypeMessage && !n.IsRead, ct);
                if (existing is not null)
                {
                    var count = PayloadCount(existing.Payload) + 1;
                    existing.SenderId = user.Id;
                    existing.ActorId = user.Id;
                    existing.Preview = preview.Length > 200 ? preview[..200] : preview;
                    existing.CreatedAt = nowN;
                    existing.Payload = NotificationFactory.PayloadJson(new
                    {
                        room_slug = room.Slug,
                        count,
                        last_message_id = message.Id,
                        sender_username = user.Username,
                    });
                }
                else
                {
                    _db.Notifications.Add(NotificationFactory.Create(
                        member.UserId, user.Id, Notification.TypeMessage, preview, room.Id,
                        new { room_slug = room.Slug, count = 1, last_message_id = message.Id, sender_username = user.Username }));
                }
            }
            await _db.SaveChangesAsync(ct);
        }

        // Step 3: advance the room's last-message pointer and the sender's own
        // read pointer (the sender has by definition read up to their message).
        var trackedRoom = await _db.Rooms.FirstAsync(r => r.Id == room.Id, ct);
        trackedRoom.LastMessageId = message.Id;
        trackedRoom.LastMessageAt = message.Timestamp;
        var senderMember = await _db.RoomMembers.FirstOrDefaultAsync(m => m.RoomId == room.Id && m.UserId == user.Id, ct);
        if (senderMember is not null)
            senderMember.LastReadMessageId = message.Id;
        await _db.SaveChangesAsync(ct);

        await tx.CommitAsync(ct);

        // Step 3 review: room_activity on each member's /ws/user sockets so
        // sidebars update last_message + unread without polling. Sent to EVERY
        // member; unread_count is per-recipient (sender's own is computed from
        // their just-advanced read pointer).
        await BroadcastRoomActivityAsync(user, room, message, resolved, ct);

        // ---------------------------- Robot response ----------------------------
        // If this is the user's Robot direct room and the sender is not the bot,
        // generate a Groq response and broadcast it as a bot message.
        // Voice-only responses: user sent a voice note, or asked to "answer in audio"/"speak"/"voice note".
        // Vision: user sent images; presign them inline and pass to Groq.
        if (user.Username != "robot")
        {
            var botUserId = await _db.RoomMembers.AsNoTracking()
                .Where(m => m.RoomId == room.Id && m.User.NormalizedUsername == "ROBOT")
                .Select(m => (long?)m.UserId)
                .FirstOrDefaultAsync(ct);
            if (botUserId is { } botId && botId > 0)
            {
                var userSentVoice = resolved.Any(r => r.Kind == AttachmentKind.Voice);
                var wantsAudio = !string.IsNullOrWhiteSpace(content) &&
                    (content.Contains("answer in audio", StringComparison.OrdinalIgnoreCase) ||
                     content.Contains("answer in voice", StringComparison.OrdinalIgnoreCase) ||
                     content.Contains("speak", StringComparison.OrdinalIgnoreCase) ||
                     content.Contains("voice note", StringComparison.OrdinalIgnoreCase) ||
                     content.Contains("talk back", StringComparison.OrdinalIgnoreCase));
                var voiceOnly = userSentVoice || wantsAudio;

                // Presign image attachments inline so Groq can fetch them.
                var imageUrls = new List<string>();
                foreach (var r in resolved.Where(r => r.Kind == AttachmentKind.Image).Take(3))
                {
                    try
                    {
                        var presigned = await _storage.PresignInlineAsync(r.File.StorageKey, r.File.DetectedMime, ct);
                        if (!string.IsNullOrWhiteSpace(presigned.Url))
                            imageUrls.Add(presigned.Url);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex, "Failed to presign image {StorageKey} for robot vision", r.File.StorageKey);
                    }
                }

                var botReply = await _robot.GetResponseAsync(user.Id, content, imageUrls, ct);
                if (!string.IsNullOrWhiteSpace(botReply))
                {
                    var replyText = botReply.Trim();
                    var botMsg = new Message
                    {
                        RoomId = room.Id,
                        SenderId = botId,
                        Content = voiceOnly ? "" : replyText,
                        Timestamp = DateTime.UtcNow,
                    };
                    _db.Messages.Add(botMsg);
                    await _db.SaveChangesAsync(ct);

                    var robotRoom = await _db.Rooms.FirstAsync(r => r.Id == room.Id, ct);
                    robotRoom.LastMessageId = botMsg.Id;
                    robotRoom.LastMessageAt = botMsg.Timestamp;
                    var botMember = await _db.RoomMembers.FirstOrDefaultAsync(m => m.RoomId == room.Id && m.UserId == botId, ct);
                    if (botMember is not null) botMember.LastReadMessageId = botMsg.Id;
                    await _db.SaveChangesAsync(ct);

                    var botUser = await _db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == botId, ct);

                    List<object> botAttachments = new();
                    if (voiceOnly)
                    {
                        // Generate TTS voice note for the bot reply
                        try
                        {
                            var audioBytes = await _robot.GetSpeechAsync(replyText, ct);
                            if (audioBytes is { Length: > 0 })
                            {
                                var sha256 = "";
                                using (var sha = System.Security.Cryptography.SHA256.Create())
                                {
                                    sha256 = Convert.ToHexString(sha.ComputeHash(audioBytes));
                                }

                                var existingFile = await _db.StoredFiles.AsNoTracking()
                                    .FirstOrDefaultAsync(s => s.Sha256 == sha256 && s.Size == audioBytes.Length && s.Status == StoredFileStatus.Verified, ct);

                                StoredFile stored;
                                if (existingFile is not null)
                                {
                                    stored = existingFile;
                                }
                                else
                                {
                                    var key = $"robot-tts/{botMsg.Id}.wav";
                                    await _storage.PutObjectAsync(key, audioBytes, "audio/wav", ct);

                                    stored = new StoredFile
                                    {
                                        Sha256 = sha256,
                                        Size = audioBytes.Length,
                                        DetectedMime = "audio/wav",
                                        StorageKey = key,
                                        Status = StoredFileStatus.Verified,
                                        RefCount = 1,
                                        ZeroSince = null,
                                        CreatedAt = DateTime.UtcNow,
                                    };
                                    _db.StoredFiles.Add(stored);
                                    await _db.SaveChangesAsync(ct);
                                }

                                var att = new MessageAttachment
                                {
                                    MessageId = botMsg.Id,
                                    FileId = stored.Id,
                                    OriginalName = "robot_reply.wav",
                                    Kind = AttachmentKind.Voice,
                                    Meta = null,
                                };
                                _db.MessageAttachments.Add(att);
                                await _db.SaveChangesAsync(ct);

                                botAttachments.Add(new
                                {
                                    id = att.Id,
                                    name = att.OriginalName,
                                    size = stored.Size,
                                    mime = stored.DetectedMime,
                                    kind = "voice",
                                    meta = (object?)null,
                                });
                            }
                        }
                        catch (Exception ex)
                        {
                            _logger.LogWarning(ex, "Robot voice response TTS failed for message {MessageId}", botMsg.Id);
                        }
                    }

                    await _manager.BroadcastAsync($"chat_{room.Slug}", JsonSerializer.Serialize(new
                    {
                        type = "message",
                        message_id = botMsg.Id,
                        message = voiceOnly ? "" : replyText,
                        username = "robot",
                        avatar_url = botUser is not null ? AvatarUrls.Of(botUser) : "",
                        timestamp = FormatTimestamp(botMsg.Timestamp),
                        client_message_id = (string?)null,
                        attachments = botAttachments,
                    }, JsonOpts), ct);
                }
            }
        }

        return JsonSerializer.Serialize(new
        {
            type = "message",
            message_id = message.Id,
            message = content,
            username = user.Username,
            avatar_url = AvatarUrls.Of(user),
            timestamp = FormatTimestamp(message.Timestamp),
            client_message_id = clientMessageId,
            attachments = attachmentDtos, // additive; old clients ignore it
            reply_to_id = message.ReplyToId,
            reply_to_sender = message.ReplyToId is { } pid ? await LoadReplySenderAsync(pid, ct) : null,
            reply_to_content = message.ReplyToId is { } pid2 ? await LoadReplyContentAsync(pid2, ct) : null,
        }, JsonOpts);
    }

    // Parent sender username for the quote bar (null when the parent is gone).
    private async Task<string?> LoadReplySenderAsync(long parentId, CancellationToken ct) =>
        await _db.Messages.AsNoTracking()
            .Where(m => m.Id == parentId)
            .Select(m => m.Sender.Username)
            .FirstOrDefaultAsync(ct);

    private async Task<string?> LoadReplyContentAsync(long parentId, CancellationToken ct)
    {
        var content = await _db.Messages.AsNoTracking()
            .Where(m => m.Id == parentId && m.MessageType == "text")
            .Select(m => m.Content)
            .FirstOrDefaultAsync(ct);
        if (string.IsNullOrEmpty(content)) return null;
        return content.Length > 120 ? content[..120] + "…" : content;
    }

    private async Task<Message?> LoadByClientMsgIdAsync(long roomId, long senderId, string clientMsgId, CancellationToken ct) =>
        await _db.Messages.AsNoTracking()
            .FirstOrDefaultAsync(m => m.RoomId == roomId && m.SenderId == senderId && m.ClientMsgId == clientMsgId, ct);

    private async Task<string> BuildDedupedFrameAsync(Message message, string username, string clientMessageId, CancellationToken ct)
    {
        var rows = await _db.MessageAttachments.AsNoTracking()
            .Where(a => a.MessageId == message.Id)
            .Select(a => new
            {
                a.Id, Name = a.OriginalName, Size = a.File.Size, Mime = a.File.DetectedMime, a.Kind, a.Meta,
            }).ToListAsync(ct);
        var atts = rows.Select(a => new Dtos.AttachmentDto
        {
            Id = a.Id, Name = a.Name, Size = a.Size, Mime = a.Mime, Kind = a.Kind,
            Meta = Files.VoiceMeta.Parse(a.Meta),
        }).ToList();
        var sender = await _db.Users.AsNoTracking()
            .Include(u => u.Profile)
            .FirstOrDefaultAsync(u => u.Username == username, ct);
        var frame = new Dictionary<string, object?>
        {
            ["type"] = "message",
            ["message_id"] = message.Id,
            ["message"] = message.Content,
            ["username"] = username,
            ["avatar_url"] = sender is null ? "" : AvatarUrls.Of(sender),
            ["timestamp"] = FormatTimestamp(message.Timestamp),
            ["client_message_id"] = clientMessageId,
            ["attachments"] = atts,
            ["deduped"] = true,
            ["reply_to_id"] = message.ReplyToId,
            ["reply_to_sender"] = message.ReplyToId is { } dpid ? await LoadReplySenderAsync(dpid, ct) : null,
            ["reply_to_content"] = message.ReplyToId is { } dpid2 ? await LoadReplyContentAsync(dpid2, ct) : null,
        };
        return JsonSerializer.Serialize(frame, JsonOpts);
    }

    private async Task BroadcastRoomActivityAsync(
        User sender, Room room, Message message,
        List<(StoredFile File, string OriginalName, string? Meta, string Kind)> resolved, CancellationToken ct)
    {
        var members = await _db.RoomMembers.AsNoTracking()
            .Where(m => m.RoomId == room.Id)
            .Select(m => new { m.UserId, m.LastReadMessageId })
            .ToListAsync(ct);
        if (members.Count == 0) return;

        var minThreshold = members.Min(m => m.LastReadMessageId ?? 0);
        var recent = await _db.Messages.AsNoTracking()
            .Where(m => m.RoomId == room.Id && m.Id > minThreshold)
            .Select(m => new { m.Id, m.SenderId })
            .ToListAsync(ct);

        string kind;
        string preview;
        if (string.IsNullOrWhiteSpace(message.Content)
            && resolved.Any(r => r.Kind == AttachmentKind.Voice
                || r.File.DetectedMime.StartsWith("audio/", StringComparison.OrdinalIgnoreCase)))
        {
            kind = "voice";
            preview = Truncate(resolved[0].OriginalName, 120);
        }
        else if (string.IsNullOrWhiteSpace(message.Content) && resolved.Count > 0)
        {
            kind = "file";
            preview = Truncate(resolved[0].OriginalName, 120);
        }
        else
        {
            kind = "text";
            preview = Truncate(message.Content, 120);
        }

        var lastMessage = new
        {
            id = message.Id,
            kind,
            preview,
            sender_username = sender.Username,
            sender_display_name = string.IsNullOrEmpty(sender.DisplayName) ? sender.Username : sender.DisplayName,
            created_at = message.Timestamp,
        };

        foreach (var member in members)
        {
            var threshold = member.LastReadMessageId ?? 0;
            var unread = recent.Count(m => m.Id > threshold && m.SenderId != member.UserId);
            var frame = new
            {
                type = "room_activity",
                room_slug = room.Slug,
                last_message = lastMessage,
                unread_count = unread,
            };
            var json = JsonSerializer.Serialize(frame, JsonOpts);
            await _userConnections.SendToUserAsync(member.UserId, json, ct);
        }
    }

    private static string SerializeMessageError(string code, string? clientMessageId, int? retryAfterSeconds = null)
    {
        var frame = new Dictionary<string, object?>
        {
            ["type"] = "message_error",
            ["code"] = code,
            ["client_message_id"] = clientMessageId,
        };
        if (retryAfterSeconds is not null)
            frame["retry_after_seconds"] = retryAfterSeconds.Value;
        return JsonSerializer.Serialize(frame, JsonOpts);
    }

    public async Task<string?> ToggleReactionAsync(User user, Room room, long messageId, string emoji, CancellationToken ct)
    {
        // Phase 1 item 7: emoji allowlist (Reactions:Allowed). Disallowed reactions
        // reuse the existing WS reaction "error" action frame.
        if (!_reactionsOptions.Allowed.Contains(emoji))
        {
            return JsonSerializer.Serialize(new
            {
                type = "reaction",
                message_id = messageId,
                emoji,
                username = user.Username,
                action = "error",
                code = "emoji_not_allowed",
            }, JsonOpts);
        }
        var message = await _db.Messages.FirstOrDefaultAsync(m => m.Id == messageId, ct);
        if (message is null)
        {
            // Django broadcast action 'error' when the message is missing.
            return JsonSerializer.Serialize(new
            {
                type = "reaction",
                message_id = messageId,
                emoji,
                username = user.Username,
                action = "error",
            }, JsonOpts);
        }

        // Non-members cannot react, even over an open socket.
        if (!await _access.CanAccessAsync(user.Id, room.Id, ct)) return null;

        var existing = await _db.MessageReactions
            .FirstOrDefaultAsync(r => r.MessageId == messageId && r.UserId == user.Id && r.Emoji == emoji, ct);

        string action;
        if (existing is not null)
        {
            _db.MessageReactions.Remove(existing);
            action = "removed";
        }
        else
        {
            _db.MessageReactions.Add(new MessageReaction
            {
                MessageId = messageId,
                UserId = user.Id,
                Emoji = emoji,
                CreatedAt = DateTime.UtcNow,
            });
            action = "added";
        }
        await _db.SaveChangesAsync(ct);

        if (action == "added")
            await NotifyReactionAsync(user, room, messageId, message.SenderId, emoji, ct);

        return JsonSerializer.Serialize(new
        {
            type = "reaction",
            message_id = messageId,
            emoji,
            username = user.Username,
            action,
        }, JsonOpts);
    }

    public Task BroadcastMessageDeletedAsync(Room room, long messageId, CancellationToken ct)
        => _manager.BroadcastAsync($"chat_{room.Slug}",
            JsonSerializer.Serialize(new { type = "message_deleted", message_id = messageId }), ct);

    public Task BroadcastAttachmentRemovedAsync(Room room, long attachmentId, CancellationToken ct)
        => _manager.BroadcastAsync($"chat_{room.Slug}",
            JsonSerializer.Serialize(new { type = "attachment_removed", attachment_id = attachmentId }), ct);

    // ---- Phase 2: typing + presence ----

    public async Task HandleTypingAsync(User user, Room room, string state, CancellationToken ct)
    {
        if (state is not ("start" or "stop")) return;

        // Throttle "start" to 1 per 2s per user+room ("stop" always passes).
        if (state == "start")
        {
            var key = $"{room.Id}:{user.Id}";
            var now = DateTime.UtcNow;
            if (TypingLastStart.TryGetValue(key, out var last) && now - last < TimeSpan.FromSeconds(2)) return;
            TypingLastStart[key] = now;
        }

        // Suppressed when the typer hides their online status.
        var showOnline = (await _db.UserSettings.AsNoTracking()
            .Where(s => s.UserId == user.Id).Select(s => (bool?)s.ShowOnline).FirstOrDefaultAsync(ct)) ?? true;
        if (!showOnline) return;

        var memberIds = await _db.RoomMembers.AsNoTracking()
            .Where(m => m.RoomId == room.Id && m.UserId != user.Id)
            .Select(m => m.UserId).ToListAsync(ct);
        // Phase 3B: typing is never shown across a block.
        var blocked = await BlocksService.BlockedWithAsync(_db, user.Id, ct);
        memberIds = memberIds.Where(id => !blocked.Contains(id)).ToList();
        if (memberIds.Count == 0) return;

        var frame = new { type = "typing", room_slug = room.Slug, username = user.Username, state };
        await _manager.SendToUsersInGroupAsync($"chat_{room.Slug}", memberIds, JsonSerializer.Serialize(frame, JsonOpts), ct);
    }

    public async Task BroadcastPresenceAsync(User subject, bool online, CancellationToken ct)
    {
        if (string.Equals(subject.Username, "robot", StringComparison.OrdinalIgnoreCase)) return;
        if (online)
            CancelPendingOffline(subject.Id);
        await BroadcastPresenceCoreAsync(_db, _userConnections, subject.Id, subject.Username, online, ct);
    }

    public void SchedulePresenceOfflineAsync(User subject)
    {
        CancelPendingOffline(subject.Id);
        var cts = new CancellationTokenSource();
        PresenceOfflineTimers[subject.Id] = cts;
        var userId = subject.Id;
        var username = subject.Username;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(10), cts.Token);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            PresenceOfflineTimers.TryRemove(userId, out _);
            if (_scopeFactory is null) return;
            try
            {
                if (_userConnections.IsConnected(userId)) return;
                using var scope = _scopeFactory.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var conns = scope.ServiceProvider.GetRequiredService<IUserConnectionManager>();
                if (conns.IsConnected(userId)) return;
                await BroadcastPresenceCoreAsync(db, conns, userId, username, false, CancellationToken.None);
            }
            catch
            {
                // Scope/server may already be disposed (e.g. tests); presence is best-effort.
            }
        });
    }

    private static void CancelPendingOffline(long userId)
    {
        if (PresenceOfflineTimers.TryRemove(userId, out var cts))
        {
            try { cts.Cancel(); cts.Dispose(); } catch { }
        }
    }

    private static async Task BroadcastPresenceCoreAsync(AppDbContext db, IUserConnectionManager conns, long subjectId, string username, bool online, CancellationToken ct)
    {
        var showOnline = (await db.UserSettings.AsNoTracking()
            .Where(s => s.UserId == subjectId).Select(s => (bool?)s.ShowOnline).FirstOrDefaultAsync(ct)) ?? true;
        if (!showOnline) return;

        // Contacts only: users sharing a direct room with the subject.
        var directRoomIds = await db.RoomMembers.AsNoTracking()
            .Where(m => m.UserId == subjectId && m.Room.RoomType == RoomTypes.Direct)
            .Select(m => m.RoomId).ToListAsync(ct);
        if (directRoomIds.Count == 0) return;
        var contacts = await db.RoomMembers.AsNoTracking()
            .Where(m => directRoomIds.Contains(m.RoomId) && m.UserId != subjectId)
            .Select(m => m.UserId).ToListAsync(ct);
        // Phase 3B: blocked contacts never receive presence.
        var blocked = await BlocksService.BlockedWithAsync(db, subjectId, ct);
        contacts = contacts.Where(id => !blocked.Contains(id)).ToList();

        var frame = new { type = "presence", username, is_online = online };
        var json = JsonSerializer.Serialize(frame, JsonOpts);
        foreach (var contactId in contacts.Distinct())
            await conns.SendToUserAsync(contactId, json, ct);
    }

    public async Task<List<Dtos.PresenceDto>> GetPresenceAsync(long viewerId, IReadOnlyList<string> usernames, CancellationToken ct)
    {
        var names = usernames
            .Select(u => u.Trim())
            .Where(u => u.Length > 0)
            .Take(50)
            .ToList();
        if (names.Count == 0) return new List<Dtos.PresenceDto>();

        var lowered = names.Select(n => n.ToLowerInvariant()).ToList();
        var users = await _db.Users.AsNoTracking()
            .Where(u => lowered.Contains(u.NormalizedUsername) || names.Contains(u.Username))
            .Select(u => new { u.Id, u.Username })
            .ToListAsync(ct);
        if (users.Count == 0) return new List<Dtos.PresenceDto>();
        var ids = users.Select(u => u.Id).ToList();

        var showOnlineById = (await _db.UserSettings.AsNoTracking()
            .Where(s => ids.Contains(s.UserId))
            .Select(s => new { s.UserId, s.ShowOnline })
            .ToListAsync(ct)).ToDictionary(s => s.UserId, s => s.ShowOnline);

        var onlineById = (await _db.UserProfiles.AsNoTracking()
            .Where(p => ids.Contains(p.UserId))
            .Select(p => new { p.UserId, p.IsOnline })
            .ToListAsync(ct)).ToDictionary(p => p.UserId, p => p.IsOnline);

        // Contacts (shared direct room) plus self.
        var directRoomIds = await _db.RoomMembers.AsNoTracking()
            .Where(m => m.UserId == viewerId && m.Room.RoomType == RoomTypes.Direct)
            .Select(m => m.RoomId).ToListAsync(ct);
        var contactIds = directRoomIds.Count == 0
            ? new HashSet<long>()
            : (await _db.RoomMembers.AsNoTracking()
                .Where(m => directRoomIds.Contains(m.RoomId))
                .Select(m => m.UserId).ToListAsync(ct)).ToHashSet();

        var result = new List<Dtos.PresenceDto>();
        // Phase 3B: blocked users are hidden from presence lookups.
        var blockedWithViewer = await BlocksService.BlockedWithAsync(_db, viewerId, ct);
        foreach (var name in names)
        {
            var user = users.FirstOrDefault(u =>
                string.Equals(u.Username, name, StringComparison.OrdinalIgnoreCase));
            if (user is null) continue;
            if (blockedWithViewer.Contains(user.Id)) continue;
            if (user.Id != viewerId && !contactIds.Contains(user.Id)) continue;
            var visible = showOnlineById.TryGetValue(user.Id, out var so) ? so : true;
            var online = !string.Equals(user.Username, "robot", StringComparison.OrdinalIgnoreCase)
                && visible && (_userConnections.IsConnected(user.Id)
                    || (onlineById.TryGetValue(user.Id, out var po) && po));
            result.Add(new Dtos.PresenceDto { Username = user.Username, IsOnline = online });
        }
        return result;
    }

    // Phase 3C: @username mentions — room members only (caller's list), max 10,
    // in order of appearance. The sender is never in the member list.
    private static HashSet<long> ParseMentions(string content, IEnumerable<(long UserId, string Username)> members)
    {
        var byUsername = members.ToDictionary(
            m => m.Username.ToLowerInvariant(), m => m.UserId, StringComparer.OrdinalIgnoreCase);
        var result = new HashSet<long>();
        foreach (Match match in Regex.Matches(content ?? "", @"@([A-Za-z0-9_.-]{2,150})"))
        {
            if (result.Count >= 10) break;
            if (byUsername.TryGetValue(match.Groups[1].Value.ToLowerInvariant(), out var id))
                result.Add(id);
        }
        return result;
    }

    private static int PayloadCount(string? payload)
    {
        if (string.IsNullOrWhiteSpace(payload)) return 1;
        try
        {
            using var doc = JsonDocument.Parse(payload);
            return doc.RootElement.TryGetProperty("count", out var c) && c.TryGetInt32(out var n) ? n : 1;
        }
        catch (JsonException)
        {
            return 1;
        }
    }

    // Phase 3C: reaction notifications go to the message sender, suppressed for
    // self-reactions, blocked pairs, muted rooms, and mentions-only recipients.
    internal async Task NotifyReactionAsync(User reactor, Room room, long messageId, long messageSenderId, string emoji, CancellationToken ct)
    {
        if (messageSenderId == reactor.Id) return;
        if (await BlocksService.IsBlockedEitherWayAsync(_db, reactor.Id, messageSenderId, ct)) return;

        var member = await _db.RoomMembers.AsNoTracking()
            .Where(m => m.RoomId == room.Id && m.UserId == messageSenderId)
            .Select(m => new { m.MutedUntil })
            .FirstOrDefaultAsync(ct);
        if (member is not null && member.MutedUntil is { } mu && mu > DateTime.UtcNow) return;

        var mentionsOnly = (await _db.UserSettings.AsNoTracking()
            .Where(s => s.UserId == messageSenderId).Select(s => (bool?)s.NotifyMentionsOnly)
            .FirstOrDefaultAsync(ct)) ?? false;
        if (mentionsOnly) return;

        _db.Notifications.Add(NotificationFactory.Create(
            messageSenderId, reactor.Id, Notification.TypeReaction,
            $"{reactor.Username} reacted {emoji} to your message", room.Id,
            new { room_slug = room.Slug, message_id = messageId, emoji }));
        await _db.SaveChangesAsync(ct);
    }

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max];

    private static string FormatTimestamp(DateTime t) =>
        t.ToString("yyyy-MM-dd HH:mm:sszzz", CultureInfo.InvariantCulture);
}


