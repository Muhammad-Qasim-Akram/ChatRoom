namespace ChatRoom.Api.Data.Entities;

// Phase 3B: a user report. reason is one of spam|harassment|impersonation|other.
public class Report
{
    public long Id { get; set; }
    public long ReporterId { get; set; }
    public long TargetUserId { get; set; }
    public string Reason { get; set; } = "";
    public string? Details { get; set; }
    public long? MessageId { get; set; }
    public DateTime CreatedAt { get; set; }

    public User Reporter { get; set; } = null!;
    public User TargetUser { get; set; } = null!;
    public Message? Message { get; set; }
}

public static class ReportReasons
{
    public static readonly string[] Allowed = { "spam", "harassment", "impersonation", "other" };
}
