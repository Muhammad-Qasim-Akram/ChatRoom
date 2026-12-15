namespace ChatRoom.Api.Data.Entities;

// Mapped to Django's "chat_notification" table (model Notification).
public class Notification
{
    // Django choices for notif_type (kept as a string to match the CharField column).
    public const string TypeMessage = "message";
    public const string TypeMention = "mention";
    public const string TypeReaction = "reaction";
    // Phase 3C additions.
    public const string TypeAddedToRoom = "added_to_room";
    public const string TypeMessageRequest = "message_request";
    public const string TypeRequestAccepted = "request_accepted";
    public const string TypeMissedCall = "missed_call";

    public long Id { get; set; }            // "id"
    public long RecipientId { get; set; }   // "recipient_id" (FK -> auth_user)
    public long SenderId { get; set; }      // "sender_id" (FK -> auth_user)
    public string NotifType { get; set; } = TypeMessage; // "notif_type" (legacy column, kept in sync with Type)
    // Phase 3C: canonical type + structured payload (jsonb) + actor + read_at.
    public string Type { get; set; } = TypeMessage;      // "type"
    public string? Payload { get; set; }                 // "payload" (jsonb)
    public long? ActorId { get; set; }                   // "actor_id" (FK -> auth_user, SetNull)
    public DateTime? ReadAt { get; set; }                // "read_at" (null while unread; IsRead kept in sync)
    public string Preview { get; set; } = ""; // "preview"
    public long? RoomId { get; set; }       // "room_id" (nullable FK -> chat_room)
    public bool IsRead { get; set; }        // "is_read"
    public DateTime CreatedAt { get; set; } // "created_at" (Django auto_now_add)

    public User Recipient { get; set; } = null!; // navigation
    public User Sender { get; set; } = null!;     // navigation
    public User? Actor { get; set; }              // navigation
    public Room? Room { get; set; }               // navigation (optional)
}