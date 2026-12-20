namespace ChatRoom.Api.Data.Entities;

// Room type constants (stored as strings to match a plain varchar column).
public static class RoomTypes
{
    public const string Public = "public";
    public const string Private = "private";
    public const string Direct = "direct";
}

// Mapped to Django's "chat_room" table (model Room).
public class Room
{
    public long Id { get; set; }            // "id"
    public string Name { get; set; } = "";  // "name" (unique)
    public string Slug { get; set; } = "";  // "slug" (unique)
    public DateTime CreatedAt { get; set; } // "created_at" (Django auto_now_add)

    // "room_type": public | private | direct. DB default is 'public' (old rows/old code keep working).
    public string RoomType { get; set; } = RoomTypes.Public;

    // "pair_key": only for direct rooms -> "<smallerUserId>:<largerUserId>".
    // Unique (filtered to direct) so there is at most one direct room per pair.
    public string? PairKey { get; set; }

    // "created_by": the user who created the room (only they can add members). Nullable for old rows.
    public long? CreatedBy { get; set; }

    // Step 3: Room description (max 200 chars, plain text) and tags (max 5, each 2-20 chars)
    public string? Description { get; set; }
    public string? Tags { get; set; } // Comma-separated lowercase tags, stored as text

    // Room avatar: creator-set image (stored_files id), served from /api/files/avatars/{id}.
    public long? AvatarFileId { get; set; } // "avatar_file_id" FK to stored_files
    public StoredFile? AvatarFile { get; set; }

    // Step 3: Last message tracking for efficient room list sorting and previews
    public long? LastMessageId { get; set; }
    public DateTime? LastMessageAt { get; set; }

    // Many-to-many with User via the Django join table "chat_room_members".
    // Step 3: Now explicit via RoomMember entity with role, joined_at, last_read_message_id
    public ICollection<RoomMember> RoomMembers { get; set; } = new List<RoomMember>();
    public ICollection<Message> Messages { get; set; } = new List<Message>();          // related_name='messages'
    public ICollection<Notification> Notifications { get; set; } = new List<Notification>(); // related_name='notifications'

    // Helper to get tags as list (parsed from comma-separated string)
    public List<string> TagList => string.IsNullOrWhiteSpace(Tags) 
        ? new List<string>() 
        : Tags.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
}