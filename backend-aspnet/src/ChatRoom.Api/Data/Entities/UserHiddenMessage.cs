namespace ChatRoom.Api.Data.Entities;

// Per-user "hide this message for me" marker.
// A hidden message stays intact for everyone else; only the marking user
// stops seeing it in their room timeline. Mapped to "user_hidden_messages".
public class UserHiddenMessage
{
    public long UserId { get; set; }     // "user_id" (FK -> auth_user) - the user who hid it
    public long MessageId { get; set; }  // "message_id" (FK -> chat_message)

    public User User { get; set; } = null!;
    public Message Message { get; set; } = null!;
}
