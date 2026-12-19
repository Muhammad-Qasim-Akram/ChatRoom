namespace ChatRoom.Api.Data.Entities;

// Mapped to Django's "chat_message" table (model Message).
public class Message
{
    public long Id { get; set; }            // "id"
    public long RoomId { get; set; }        // "room_id" (FK -> chat_room)
    public long SenderId { get; set; }      // "sender_id" (FK -> auth_user)
    public string Content { get; set; } = ""; // "content"
    public string? ClientMsgId { get; set; } // "client_msg_id" (Phase 2 idempotent sends; unique per room+sender)
    public DateTime Timestamp { get; set; } // "timestamp" (Django auto_now_add)
    public string MessageType { get; set; } = "text";
    public Guid? CallId { get; set; }
    public long? ReplyToId { get; set; }      // "reply_to_id": quoted parent message (nullable)

    public Room Room { get; set; } = null!;  // navigation
    public User Sender { get; set; } = null!; // navigation
    public Call? Call { get; set; }
    public Message? ReplyTo { get; set; }     // navigation: quoted parent
    public ICollection<MessageReaction> Reactions { get; set; } = new List<MessageReaction>(); // related_name='reactions'
}