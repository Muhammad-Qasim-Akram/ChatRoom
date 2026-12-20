using System.ComponentModel.DataAnnotations;
using System.Text.Json;

namespace ChatRoom.Api.Dtos;

// Response DTOs mirror the DRF serializers exactly (snake_case via global policy).
// Field names match chat/serializers.py so the frontend sees identical JSON.

public class RoomDto
{
    public long Id { get; set; }
    public string Name { get; set; } = "";
    public string Slug { get; set; } = "";
    public DateTime CreatedAt { get; set; }
    public int MessageCount { get; set; }   // "message_count"
    public int MembersCount { get; set; }   // "members_count"
    public string Type { get; set; } = "public"; // "type": public | private | direct
    
    // Step 3: Description and tags
    public string? Description { get; set; }
    public List<string> Tags { get; set; } = new();
    public string AvatarUrl { get; set; } = ""; // "avatar_url" (derived from avatar_file_id)
}

public class RoomDetailDto : RoomDto
{
    public List<MessageDto> RecentMessages { get; set; } = new(); // "recent_messages" (last 50, ascending)
    public List<UserSearchResultDto> Members { get; set; } = new(); // "members"
    public long? CreatedBy { get; set; } // "created_by" - room creator
}

public class MessageDto
{
    public long Id { get; set; }
    public long Room { get; set; }            // room id (FK)
    public long Sender { get; set; }          // sender id (FK)
    public string SenderUsername { get; set; } = "";
    public string SenderAvatarUrl { get; set; } = "";
    public string Content { get; set; } = "";
    public DateTime Timestamp { get; set; }
    public string MessageType { get; set; } = "text";
    public Guid? CallId { get; set; }
    public bool Seen { get; set; }              // "seen": viewer sent it and another member has read up to it
    public List<MessageReactionDto> Reactions { get; set; } = new();
    public List<AttachmentDto> Attachments { get; set; } = new();
    public long? ReplyToId { get; set; }                    // "reply_to_id"
    public string? ReplyToSender { get; set; }               // "reply_to_sender" (snapshot for the quote bar)
    public string? ReplyToContent { get; set; }              // "reply_to_content" (truncated quote snippet)
}

public class MessageReactionDto
{
    public long Id { get; set; }
    public long Message { get; set; }         // message id (FK)
    public long User { get; set; }            // user id (FK)
    public string Username { get; set; } = "";
    public string Emoji { get; set; } = "";
    public DateTime CreatedAt { get; set; }
}

// POST /api/chat/messages/{id}/translate body
public class TranslateRequest
{
    public string Language { get; set; } = ""; // "ur" | "hi" | "pa"
}

public class NotificationDto
{
    public long Id { get; set; }
    public string SenderUsername { get; set; } = "";
    public string SenderAvatarUrl { get; set; } = "";
    public string NotifType { get; set; } = "";   // "notif_type" (legacy, mirrors type)
    public string Preview { get; set; } = "";
    public string? RoomSlug { get; set; }         // "room_slug" (nullable)
    public bool IsRead { get; set; }              // "is_read"
    public DateTime CreatedAt { get; set; }
    // Phase 3C additions (additive).
    public string Type { get; set; } = "message";
    public JsonElement? Payload { get; set; }
    public long? ActorId { get; set; }
    public string? ActorUsername { get; set; }
    public DateTime? ReadAt { get; set; }
}

public class NotificationListResponseDto
{
    public List<NotificationDto> Items { get; set; } = new();
    public string? NextCursor { get; set; }
}

public class UserProfileDto
{
    public string Username { get; set; } = "";
    public string Email { get; set; } = "";
    public string DisplayName { get; set; } = "";   // "display_name"
    public string Bio { get; set; } = "";
    public string AvatarUrl { get; set; } = "";     // "avatar_url"
    public bool IsOnline { get; set; }              // "is_online"
    public DateTime LastSeen { get; set; }          // "last_seen"
}

// Settings DTOs
public class UserSettingsDto
{
    public bool Discoverable { get; set; }
    public string AddToGroups { get; set; } = "contacts";
    public bool RequireMessageApproval { get; set; }
    public bool ShowOnline { get; set; }
    public bool ReadReceipts { get; set; }
    public bool NotifySounds { get; set; }
    public bool NotifyDesktop { get; set; }
    public bool NotifyMentionsOnly { get; set; }
    public bool AutoDownloadMedia { get; set; }
    public string Theme { get; set; } = "system";
    public bool RobotEnabled { get; set; } = true;
    public DateTime UpdatedAt { get; set; }
}

// ---- request DTOs ----

public class CreateRoomRequest
{
    // Name is required for normal rooms; optional for direct (a name is generated).
    public string? Name { get; set; }

    // "public" | "private". Missing => public (old callers keep working).
    public string? Type { get; set; }

    // Usernames to add. Exactly 1 other user => a direct room.
    public List<string>? Members { get; set; }

    // Step 3: Optional description (max 200 chars) and tags (max 5)
    public string? Description { get; set; }
    public List<string>? Tags { get; set; }
}

public class AddMembersRequest
{
    public List<string>? Members { get; set; }
}

public class AddMemberSkipDto
{
    public string Username { get; set; } = "";
    public string Reason { get; set; } = "";
}

public class AddMembersResponseDto
{
    public RoomDto Room { get; set; } = null!;
    public List<string> Added { get; set; } = new();
    public List<AddMemberSkipDto> Skipped { get; set; } = new();
}

public class UserSearchResultDto
{
    public long Id { get; set; }
    public string Username { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string AvatarUrl { get; set; } = "";
    // Email is never returned in search results
}

public class ReactRequest
{
    // emoji is validated in the service to return Django's exact 400 message.
    public string? Emoji { get; set; }
}

public class UpdateProfileRequest
{
    public string? DisplayName { get; set; }      // "display_name"
    public string? Username { get; set; }
    public string? Bio { get; set; }
    public long? AvatarFileId { get; set; }       // "avatar_file_id"
    public string? AvatarUrl { get; set; }        // "avatar_url" (legacy)
}

public class UpdateSettingsRequest
{
    public bool? Discoverable { get; set; }
    public string? AddToGroups { get; set; }
    public bool? RequireMessageApproval { get; set; }
    public bool? ShowOnline { get; set; }
    public bool? ReadReceipts { get; set; }
    public bool? NotifySounds { get; set; }
    public bool? NotifyDesktop { get; set; }
    public bool? NotifyMentionsOnly { get; set; }
    public bool? AutoDownloadMedia { get; set; }
    public string? Theme { get; set; }
    public bool? RobotEnabled { get; set; }
}

// ---- Phase 2 presence ----

public class PresenceDto
{
    public string Username { get; set; } = "";
    public bool IsOnline { get; set; }
}

// ---- Step 3: Room list, read state, discover, members ----

public class LastMessagePreviewDto
{
    public long Id { get; set; }
    public string Kind { get; set; } = "text"; // text | voice | file | call_log
    public string Preview { get; set; } = ""; // Plain text, max 120 chars
    public string SenderUsername { get; set; } = "";
    public string SenderDisplayName { get; set; } = "";
    public DateTime CreatedAt { get; set; }
}

public class PeerDto
{
    public string Username { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string AvatarUrl { get; set; } = "";
    public bool? IsOnline { get; set; } // Only present if peer has show_online=true
}

public class MemberPreviewDto
{
    public string Username { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string AvatarUrl { get; set; } = "";
}

public class RoomListItemDto
{
    public long Id { get; set; }
    public string Name { get; set; } = "";
    public string Slug { get; set; } = "";
    public string Type { get; set; } = "public";
    public string? Description { get; set; }
    public string AvatarUrl { get; set; } = "";
    public List<string> Tags { get; set; } = new();
    public DateTime CreatedAt { get; set; }
    public int MemberCount { get; set; }
    public string Role { get; set; } = "member"; // owner | member (caller's role)
    public LastMessagePreviewDto? LastMessage { get; set; }
    public DateTime? LastMessageAt { get; set; }
    public int UnreadCount { get; set; }
    public bool Muted { get; set; } // Phase 3C: caller's mute on this room is active
    public PeerDto? Peer { get; set; } // For direct rooms only
    public List<MemberPreviewDto> MemberPreviews { get; set; } = new(); // For non-direct rooms, up to 3
}

public class RoomListResponseDto
{
    public List<RoomListItemDto> Items { get; set; } = new();
    public string? NextCursor { get; set; }
}

public class UpdateRoomRequest
{
    public string? Name { get; set; }
    public string? Description { get; set; }
    public List<string>? Tags { get; set; }
    public long? AvatarFileId { get; set; } // "avatar_file_id" (owner-set room avatar)
}

public class MarkReadRequest
{
    public long UpToMessageId { get; set; }
}

public class MarkReadResponseDto
{
    public int UnreadCount { get; set; }
}

public class DiscoverRoomDto
{
    public string Name { get; set; } = "";
    public string Slug { get; set; } = "";
    public string? Description { get; set; }
    public List<string> Tags { get; set; } = new();
    public int MemberCount { get; set; }
    public List<MemberPreviewDto> MemberPreviews { get; set; } = new();
    public DateTime CreatedAt { get; set; }
}

public class DiscoverResponseDto
{
    public List<DiscoverRoomDto> Items { get; set; } = new();
    public string? NextCursor { get; set; }
}

public class RoomMemberDto
{
    public string Username { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string AvatarUrl { get; set; } = "";
    public string Role { get; set; } = "member"; // owner | member
    public DateTime JoinedAt { get; set; }
    public bool? IsOnline { get; set; } // Only present if show_online=true
}

public class RoomMembersResponseDto
{
    public List<RoomMemberDto> Items { get; set; } = new();
    public string? NextCursor { get; set; }
}

// ---- Phase 3A: message requests ----

public class CreateMessageRequestRequest
{
    public string ToUsername { get; set; } = "";
    public string? FirstMessage { get; set; }
}

public class MessageRequestDto
{
    public long Id { get; set; }
    public string FromUsername { get; set; } = "";
    public string FromAvatarUrl { get; set; } = "";
    public string ToUsername { get; set; } = "";
    public string Status { get; set; } = "pending";
    public string FirstMessage { get; set; } = "";
    public DateTime CreatedAt { get; set; }
    public DateTime ExpiresAt { get; set; }
    public DateTime? RespondedAt { get; set; }
}

// ---- Phase 3B: blocks + reports ----

public class BlockDto
{
    public string Username { get; set; } = "";
    public DateTime CreatedAt { get; set; }
}

public class CreateReportRequest
{
    public string Username { get; set; } = "";
    public string Reason { get; set; } = "";
    public string? Details { get; set; }
    public long? MessageId { get; set; }
}

public class ReportDto
{
    public long Id { get; set; }
    public string Username { get; set; } = "";
    public string Reason { get; set; } = "";
    public DateTime CreatedAt { get; set; }
}