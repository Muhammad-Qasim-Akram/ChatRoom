namespace ChatRoom.Api.Data.Entities;

public class PasswordResetRequest
{
    public long Id { get; set; }
    public string EmailNormalized { get; set; } = "";
    public string Ip { get; set; } = "";
    public DateTime CreatedAt { get; set; }
}