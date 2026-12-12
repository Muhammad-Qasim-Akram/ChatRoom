namespace ChatRoom.Api.Data.Entities;

// Phase 3B: a user block (blocker -> blocked), unique per ordered pair.
public class UserBlock
{
    public long Id { get; set; }
    public long BlockerId { get; set; }
    public long BlockedId { get; set; }
    public DateTime CreatedAt { get; set; }

    public User Blocker { get; set; } = null!;
    public User Blocked { get; set; } = null!;
}
