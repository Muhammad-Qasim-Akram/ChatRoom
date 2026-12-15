namespace ChatRoom.Api.Data.Entities;

// Phase 3A: a message request from one user to another. At most one pending
// request per ordered pair (partial unique index). Expires after the configured
// window (default 30 days); expiry is applied lazily + by a cleanup sweep.
public class MessageRequest
{
    public long Id { get; set; }
    public long FromUserId { get; set; }
    public long ToUserId { get; set; }
    public string Status { get; set; } = MessageRequestStatuses.Pending; // pending|accepted|declined|cancelled|expired
    public string FirstMessage { get; set; } = "";
    public DateTime CreatedAt { get; set; }
    public DateTime ExpiresAt { get; set; }
    public DateTime? RespondedAt { get; set; }

    public User FromUser { get; set; } = null!;
    public User ToUser { get; set; } = null!;
}

public static class MessageRequestStatuses
{
    public const string Pending = "pending";
    public const string Accepted = "accepted";
    public const string Declined = "declined";
    public const string Cancelled = "cancelled";
    public const string Expired = "expired";
}
