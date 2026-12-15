namespace ChatRoom.Api.Data.Entities;

// Explicit join entity for room membership (replaces implicit many-to-many).
// Step 3: Adds role, joined_at, and last_read_message_id for read state tracking.
public class RoomMember
{
    public long RoomId { get; set; }
    public long UserId { get; set; }

    // "role": owner | member (backfilled from Room.CreatedBy)
    public string Role { get; set; } = "member";

    // When user joined the room
    public DateTime JoinedAt { get; set; } = DateTime.UtcNow;

    // Step 3 Part B: Last read message ID for unread count calculation
    // Nullable: null means user has read nothing (or room has no messages)
    public long? LastReadMessageId { get; set; }

    // Phase 3C: per-room notification mute (null = not muted). Expired mutes are
    // treated as unmuted everywhere; they are cleared lazily on access.
    public DateTime? MutedUntil { get; set; }

    // Navigation properties
    public Room Room { get; set; } = null!;
    public User User { get; set; } = null!;
}

// Role constants
public static class RoomRoles
{
    public const string Owner = "owner";
    public const string Member = "member";
}
