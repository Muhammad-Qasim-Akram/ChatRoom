namespace ChatRoom.Api.Data.Entities;

public enum SignupOutcome
{
    LinkSent = 1,
    ExistingAccountNotice = 2,
}

public class SignupRequest
{
    public long Id { get; set; }
    public string EmailNormalized { get; set; } = "";
    public string? TokenHash { get; set; }
    public DateTime ExpiresAt { get; set; }
    public DateTime? UsedAt { get; set; }
    public DateTime CreatedAt { get; set; }
    public string Ip { get; set; } = "";
    public SignupOutcome Outcome { get; set; }
}
